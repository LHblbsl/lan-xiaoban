-- 蓝小板独立白板 · 专属云端数据表（与正式蓝小板的 feedback/devices/replies 完全隔离）
-- 在 CloudBase PostgreSQL 的 SQL 编辑器中整段执行。不会修改或读取原有表。

create table if not exists wb_devices (
  fp            text primary key,
  hardware_id   text not null default '',
  info          jsonb not null default '{}'::jsonb,
  last_version  text not null default '',
  session_count int not null default 0,
  first_seen    timestamptz not null default now(),
  last_seen     timestamptz not null default now()
);
create index if not exists wb_devices_last_seen on wb_devices(last_seen desc);
create index if not exists wb_devices_hardware on wb_devices(hardware_id);

create table if not exists wb_feedback (
  id           text primary key,
  fp           text not null references wb_devices(fp) on delete cascade,
  kind         text not null default 'feedback',
  text         text not null default '',
  contact      text,
  app_version  text not null default '',
  at           timestamptz not null default now(),
  status       text not null default 'new',
  priority     text not null default 'normal',
  notes        text not null default '',
  reply_count  int not null default 0,
  updated_at   timestamptz not null default now()
);
create index if not exists wb_feedback_fp_at on wb_feedback(fp, at desc);
create index if not exists wb_feedback_at on wb_feedback(at desc);

create table if not exists wb_feedback_media (
  id          bigserial primary key,
  feedback_id text not null references wb_feedback(id) on delete cascade,
  kind        text not null check (kind in ('image','audio')),
  idx         int not null default 0,
  name        text not null default '',
  mime        text not null,
  bytes       int not null,
  seconds     int not null default 0,
  data        text not null
);
create index if not exists wb_feedback_media_fid on wb_feedback_media(feedback_id, idx);

create table if not exists wb_replies (
  id          bigserial primary key,
  fp          text,
  feedback_id text references wb_feedback(id) on delete cascade,
  text        text not null,
  visibility  text not null default 'private' check (visibility in ('private','public')),
  created_at  timestamptz not null default now()
);
create index if not exists wb_replies_fid on wb_replies(feedback_id, created_at);
create index if not exists wb_replies_fp on wb_replies(fp, created_at desc);

create table if not exists wb_chat_messages (
  id           text primary key,
  fp           text not null references wb_devices(fp) on delete cascade,
  display_name text not null default '用户',
  text         text not null,
  visibility   text not null default 'private' check (visibility in ('public','private')),
  hidden       boolean not null default false,
  created_at   timestamptz not null default now(),
  updated_at   timestamptz not null default now()
);
create index if not exists wb_chat_public on wb_chat_messages(visibility, hidden, created_at desc);
create index if not exists wb_chat_fp on wb_chat_messages(fp, created_at desc);

create table if not exists wb_announcements (
  id         text primary key,
  title      text not null,
  body       text not null,
  pinned     boolean not null default false,
  enabled    boolean not null default true,
  created_at timestamptz not null default now(),
  updated_at timestamptz not null default now()
);

create table if not exists wb_settings (
  id         text primary key,
  value      jsonb not null default '{}'::jsonb,
  updated_at timestamptz not null default now()
);
insert into wb_settings(id, value) values ('community', jsonb_build_object(
  'community_enabled', true, 'community_default_public', false,
  'chat_per_hour', 3, 'chat_per_day', 30, 'feedback_per_day', 3
)) on conflict (id) do nothing;

create table if not exists wb_releases (
  id           text primary key,
  version      text not null,
  url          text not null,
  sha256       text not null,
  size         bigint not null default 0,
  notes        text not null default '',
  enabled      boolean not null default true,
  published_at timestamptz not null default now(),
  created_at   timestamptz not null default now()
);
create index if not exists wb_releases_pub on wb_releases(enabled, published_at desc);

-- 服务端原子限流桶。先用 INSERT ... ON CONFLICT 占用额度，并发请求也不会超发。
create table if not exists wb_rate (
  k     text not null,
  win   text not null,
  n     int  not null default 0,
  primary key (k, win)
);

create or replace function wb_take_rate(p_key text, p_win text, p_limit int)
returns boolean
language plpgsql
security definer
as $$
declare
  v_n int;
begin
  if p_limit < 1 then return false; end if;
  insert into wb_rate(k, win, n) values (p_key, p_win, 1)
  on conflict (k, win) do update set n = wb_rate.n + 1
    where wb_rate.n < p_limit
  returning n into v_n;
  return found and v_n <= p_limit;
end;
$$;
revoke all on function wb_take_rate(text, text, int) from public;

-- 多桶原子限流：按顺序占用全部桶，任一桶超限时整个子事务回滚，避免部分扣额度或并发超发。
create or replace function wb_take_rate_many(p_keys text[], p_wins text[], p_limits int[])
returns boolean
language plpgsql
security definer
as $$
declare
  v_len int;
  v_i int;
  v_n int;
begin
  v_len := coalesce(array_length(p_keys, 1), 0);
  if v_len = 0
     or v_len <> coalesce(array_length(p_wins, 1), 0)
     or v_len <> coalesce(array_length(p_limits, 1), 0) then
    return false;
  end if;
  for v_i in 1..v_len loop
    if p_limits[v_i] is null or p_limits[v_i] < 1 then
      raise exception 'rate_limited';
    end if;
    insert into wb_rate(k, win, n) values (p_keys[v_i], p_wins[v_i], 1)
    on conflict (k, win) do update set n = wb_rate.n + 1
      where wb_rate.n < p_limits[v_i]
    returning n into v_n;
    if not found or v_n > p_limits[v_i] then
      raise exception 'rate_limited';
    end if;
  end loop;
  return true;
exception
  when others then
    return false;
end;
$$;
revoke all on function wb_take_rate_many(text[], text[], int[]) from public;

-- 注意：不修改原有 feedback / replies / devices / quota / announcements 表。
-- 建议在 CloudBase 数据库访问策略里让 wb_* 只通过云函数的服务端 API Key 访问。

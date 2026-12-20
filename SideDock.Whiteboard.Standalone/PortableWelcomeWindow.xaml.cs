using System.Windows;

namespace SideDock.Whiteboard.Standalone;

public partial class PortableWelcomeWindow : Window
{
    public bool AutoStartChosen { get; private set; } = true;
    public bool SkipGuideChosen { get; private set; }
    public bool AssociateLanChosen { get; private set; } = true;

    public PortableWelcomeWindow()
    {
        InitializeComponent();
        Loaded += (_, _) => GuideBtn.Focus();
    }

    void Choose(bool skip)
    {
        AutoStartChosen = AutoStartChk.IsChecked == true;
        AssociateLanChosen = LanAssocChk.IsChecked == true;
        SkipGuideChosen = skip;
        DialogResult = true;
    }

    void Guide_Click(object sender, RoutedEventArgs e) => Choose(false);
    void Skip_Click(object sender, RoutedEventArgs e) => Choose(true);
}

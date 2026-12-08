using AgentBar.Core.Ledger;
using AgentBar.Core.Requests;
using AgentBar.Core.Rules;
using AgentBar.Core.Settings;
using AgentBar.Core.Surfaces;
using AgentBar.Welcome;

namespace AgentBar.Settings;

/// The app's windows behind `Seams.Windows`: the surfaces (tray, island) ask for a window
/// by name and never construct one, so neither renders the other's code (rule 2).
public sealed class AppWindows : IAppWindows
{
    public static AppWindows Shared { get; } = new();

    private AppWindows() { }

    /// "appearance" is the welcome window, as on macOS: the presentation choice lives
    /// there, not on a page. Anything unknown opens Settings on the page it was last on.
    public void ShowSettings(string? page = null)
    {
        if (page == "appearance")
        {
            ShowWelcome();
            return;
        }
        SettingsWindow.Shared.ShowPage(page is null ? null : SettingsPages.FromRaw(page));
    }

    public void RefreshSettingsIfVisible()
    {
        if (SettingsWindow.IsShowing) SettingsWindow.Shared.RefreshIfVisible();
    }

    public void ShowWelcome() => WelcomeWindow.Shared.ShowWindow(firstRun: false);

    /// The launcher is the extras' (`LauncherPanel`): at launch `Seams.Windows` becomes
    /// `ExtrasHost.Windows(AppWindows.Shared)`, which answers these two and passes every
    /// other member through. Reached directly, there is no launcher to show.
    public void ShowLauncher() { }

    public bool LauncherShortcutEnabled => false;

    /// Opens the sheet filled in from the card; the person still presses Save (rule 3).
    public void AddRule(string decision, ApprovalRequest request, string cwd) =>
        SettingsWindow.Shared.AddRuleFrom(
            new RuleText.Prefill(decision, DecisionLedger.Shape(request), cwd, request.Display));
}

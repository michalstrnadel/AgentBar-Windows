using System;
using System.Windows;
using System.Windows.Controls;
using AgentBar.Awake;
using AgentBar.Core.Usage;
using AgentBar.Surfaces;

namespace AgentBar.Settings;

/// Settings ▸ Usage's Claude quota: the switch, the line that says what the last attempt
/// did, **Check now** and **Use a token…** (macOS `SettingsWindow`'s `claudeQuotaBox`,
/// `quotaCheck`, `quotaToken`). Read-only and off until switched on, as on macOS: it asks
/// api.anthropic.com for the percentages every five minutes (`ClaudeQuota`, polled by
/// `UsageCenter`) and never writes anything anywhere but its own token.
///
/// No **Sign in to Claude…**: the macOS one is claude.ai's login page in a WebKit window
/// of AgentBar's own. On Windows that window would need WebView2, a package this app
/// does not take for one button whose job is already done — Claude Code keeps its login
/// in a plain `.credentials.json` that AgentBar reads without a prompt, and a pasted token
/// covers a login kept anywhere else. PARITY.md records the gap.
public sealed partial class SettingsWindow
{
    private AwakeSwitch _claudeQuota = null!;
    private TextBlock _quotaStatus = null!;
    private Button _quotaCheck = null!;
    private Button _quotaToken = null!;
    private bool _watchingQuota;

    private void BuildQuotaControls()
    {
        _claudeQuota = SettingsChrome.Toggle("Ask Anthropic for Claude's usage", ToggleClaudeQuota);
        // Everywhere else a failed reading is silent, because an error message where a
        // number belongs is worse than an empty space. Here it is the opposite: this is
        // the switch that caused it, and a switch that does nothing and says nothing
        // cannot be told from a broken one.
        _quotaStatus = SettingsChrome.Caption("");
        _quotaStatus.TextWrapping = TextWrapping.Wrap;
        _quotaCheck = SettingsChrome.SmallButton("Check now", CheckQuotaNow);
        _quotaCheck.ToolTip = "Asks straight away instead of waiting for the next five-minute turn.";
        // For the PC whose sessions run under their own CLAUDE_CONFIG_DIR, or sign in
        // some other way: a token handed over on purpose.
        _quotaToken = SettingsChrome.SmallButton("Use a token…", EditQuotaToken);
    }

    private FrameworkElement QuotaCard() => SettingsChrome.Card(
        SettingsChrome.Row("Ask Anthropic for Claude's usage",
                           "Claude keeps its percentages on its own servers. Switch this on and AgentBar asks "
                           + "every five minutes with Claude Code's own login on this PC, or a token you give it.",
                           _claudeQuota),
        Note(_quotaStatus),
        SettingsChrome.CustomRow(SettingsChrome.Horizontal(_quotaCheck, _quotaToken)));

    private void WatchQuota(bool on)
    {
        if (on == _watchingQuota) return;
        _watchingQuota = on;
        if (on)
        {
            ClaudeQuota.Shared.StatusChanged += OnQuotaStatus;
            ClaudeWebQuota.Shared.StatusChanged += OnQuotaStatus;
        }
        else
        {
            ClaudeQuota.Shared.StatusChanged -= OnQuotaStatus;
            ClaudeWebQuota.Shared.StatusChanged -= OnQuotaStatus;
        }
    }

    private void OnQuotaStatus() => Dispatcher.BeginInvoke(SyncQuota);

    /// Switching it on asks for the number now rather than in five minutes — a switch
    /// that appears to do nothing for the first tick reads as broken.
    private void ToggleClaudeQuota()
    {
        ClaudeQuota.Enabled = _claudeQuota.On;
        if (ClaudeQuota.Enabled)
            _ = ClaudeQuota.Shared.CheckNow(deliberate: false, changed: () => _ = UsageCenter.Shared.Refresh());
        _ = UsageCenter.Shared.Refresh();
        SyncQuota();
        Changed();
    }

    private void CheckQuotaNow()
    {
        _ = ClaudeQuota.Shared.CheckNow(changed: () => _ = UsageCenter.Shared.Refresh());
        _ = ClaudeWebQuota.Shared.CheckNow(changed: () => _ = UsageCenter.Shared.Refresh());
        SyncQuota();
    }

    private void EditQuotaToken()
    {
        var stored = ClaudeQuota.StoredToken() is not null;
        var dialog = new TokenDialog(stored) { Owner = this };
        if (dialog.ShowDialog() != true) return;
        if (dialog.Remove) ClaudeQuota.SetStoredToken(null);
        else if (dialog.Token.Length > 0) ClaudeQuota.SetStoredToken(dialog.Token);
        else return;
        // Whatever changed, find out now rather than at the next five-minute turn: the
        // sentence under the switch is the only feedback this has.
        if (ClaudeQuota.Enabled)
            _ = ClaudeQuota.Shared.CheckNow(deliberate: false, changed: () => _ = UsageCenter.Shared.Refresh());
        SyncQuota();
    }

    /// The switch, the buttons and the sentence, from what is stored and the last attempt.
    private void SyncQuota()
    {
        _claudeQuota.On = ClaudeQuota.Enabled;
        _quotaCheck.IsEnabled = ClaudeQuota.Enabled;
        _quotaToken.Content = ClaudeQuota.StoredToken() is not null ? "Replace token…" : "Use a token…";
        // Whichever door is actually in use is the one whose news this is.
        var status = ClaudeWeb.Connected ? ClaudeWebQuota.Shared.Status : ClaudeQuota.Shared.CurrentStatus;
        _quotaStatus.Text = ClaudeQuota.Sentence(status);
    }

    /// macOS's NSAlert with a secure field, as a small modal window. The token goes to
    /// DPAPI (`DpapiClaudeSecretStore`), never to settings.json.
    private sealed class TokenDialog : Window
    {
        private readonly PasswordBox _token = new() { Width = 320, Margin = new Thickness(0, 10, 0, 0) };
        public string Token => _token.Password.Trim();
        public bool Remove { get; private set; }

        public TokenDialog(bool stored)
        {
            Title = stored ? "Replace the token AgentBar is using?" : "Use a token of your own";
            SizeToContent = SizeToContent.WidthAndHeight;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;

            var text = SettingsChrome.Caption(
                "Run `claude setup-token` in a terminal and paste what it prints. It is kept encrypted for your "
                + "Windows account (DPAPI) and used for nothing but the five-minute request to api.anthropic.com "
                + "for your quota.\n\nYou need this only when Claude Code signs in somewhere AgentBar cannot read, "
                + "such as under its own CLAUDE_CONFIG_DIR.");
            text.TextWrapping = TextWrapping.Wrap;
            text.MaxWidth = 320;
            _token.ToolTip = "sk-ant-…";

            var save = new Button { Content = "Save", IsDefault = true, MinWidth = 72, Margin = new Thickness(6, 0, 0, 0) };
            save.Click += (_, _) => DialogResult = true;
            var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 72, Margin = new Thickness(6, 0, 0, 0) };
            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 12, 0, 0),
            };
            if (stored)
            {
                var remove = new Button { Content = "Remove", MinWidth = 72 };
                remove.Click += (_, _) => { Remove = true; DialogResult = true; };
                buttons.Children.Add(remove);
            }
            buttons.Children.Add(cancel);
            buttons.Children.Add(save);

            var stack = new StackPanel { Margin = new Thickness(16) };
            stack.Children.Add(text);
            stack.Children.Add(_token);
            stack.Children.Add(buttons);
            Content = stack;
            Loaded += (_, _) => _token.Focus();
        }
    }
}

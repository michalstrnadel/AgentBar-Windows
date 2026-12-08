using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AgentBar.Core.Extras;
using AgentBar.Core.Settings;
using AgentBar.Decisions;
using AgentBar.Surfaces;

namespace AgentBar.Settings;

/// Settings ▸ Phone (`PhonePage`): approvals on the phone through ntfy. Off until it
/// is switched on here — no link, rule or agent output may turn it on (CLAUDE.md rule 2).
///
/// The page only stores the relay's own preferences (`PhoneRelayPrefs`) and asks the relay to re-read them;
/// the relay itself is `PhoneRelayHost`, reached through `SettingsSeams.Extras`.
///
/// Like macOS, the subscribe link is drawn as a QR code to scan with the phone
/// (`QrCode` in Core: byte mode, level M, no package), beside the link as text with a
/// copy button.
public sealed class PhonePage : UserControl
{
    private const string Untested = "A notification with one button proves the whole path.";

    public event Action? Changed;

    private readonly AwakeSwitch _on;
    private readonly ComboBox _when;
    private readonly AwakeSwitch _command;
    private readonly TextBlock _topic = SettingsChrome.Title("", 12.5);
    private readonly TextBlock _link = SettingsChrome.Caption("");
    private readonly TextBlock _server = SettingsChrome.Caption("");
    private readonly QrView _qr = new();
    private readonly Button _test;
    private readonly TextBlock _result = SettingsChrome.Caption(Untested);
    private bool _reloading;

    public PhonePage()
    {
        _on = SettingsChrome.Toggle("Send requests to my phone", ToggleOn);
        _when = SettingsChrome.Popup(new[]
        {
            ("When I'm Away", PhoneRelay.When.Away),
            ("Always", PhoneRelay.When.Always),
        }, WhenChanged);
        _command = SettingsChrome.Toggle("Include the command", ToggleCommand);
        _test = SettingsChrome.SmallButton("Send a Test", SendTest);
        _topic.FontFamily = MarkdownView.Mono;
        _link.FontFamily = MarkdownView.Mono;
        _link.TextWrapping = TextWrapping.Wrap;
        _result.TextWrapping = TextWrapping.Wrap;

        var intro = SettingsChrome.Header("Answer requests from your phone, through ntfy. What waits on you is "
                                          + "sent to the ntfy server; nothing else ever leaves the PC.");
        var subscribe = new StackPanel();
        subscribe.Children.Add(SettingsChrome.Caption(
            "Install ntfy on your phone and open this link there, or subscribe to the topic below."));
        subscribe.Children.Add(_link);
        subscribe.VerticalAlignment = VerticalAlignment.Center;
        var scan = new DockPanel { LastChildFill = true };
        _qr.Margin = new Thickness(0, 4, 14, 4);
        DockPanel.SetDock(_qr, Dock.Left);
        scan.Children.Add(_qr);
        scan.Children.Add(subscribe);
        var topicRow = SettingsChrome.Line(_topic, SettingsChrome.Horizontal(
            SettingsChrome.SmallButton("Copy Link", CopyLink),
            SettingsChrome.SmallButton("Copy Topic", CopyTopic),
            SettingsChrome.SmallButton("New Topic…", NewTopic)));

        var stack = new StackPanel();
        stack.Children.Add(intro);
        stack.Children.Add(SettingsChrome.Card(
            SettingsChrome.Row("Send requests to my phone", _on),
            SettingsChrome.Row("When", "Away means the screen is locked or untouched for two minutes.", _when),
            SettingsChrome.Row("Include the command",
                "Allow comes only with a command short enough to read whole. Off: who waits where, and Deny.",
                _command)));
        stack.Children.Add(SettingsChrome.Card(
            SettingsChrome.CustomRow(scan, 60),
            SettingsChrome.CustomRow(topicRow),
            LiveRow("Server", _server, SettingsChrome.SmallButton("Change…", ChangeServer)),
            LiveRow("Try the way there and back", _result, _test)));
        stack.Children.Add(SettingsChrome.Caption(
            "Anyone who knows the topic can read what is sent and answer it — treat it like a password."));
        Content = stack;
        Reload();
    }

    /// `SettingsChrome.Row` with a subtitle that changes after it is drawn.
    private static FrameworkElement LiveRow(string title, TextBlock subtitle, FrameworkElement control)
    {
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(SettingsChrome.Title(title));
        subtitle.Margin = new Thickness(0, 2, 0, 0);
        text.Children.Add(subtitle);
        return SettingsChrome.CustomRow(SettingsChrome.Line(text, control));
    }

    public void Reload()
    {
        _reloading = true;
        try
        {
            var d = SurfacePrefs.Shared;
            var enabled = PhoneRelayPrefs.Enabled(d);
            _on.On = enabled;
            SettingsChrome.Select(_when, PhoneRelayPrefs.When(d));
            _command.On = PhoneRelayPrefs.Detail(d) == PhoneRelay.Detail.Full;
            var topic = PhoneRelayPrefs.Topic(d);
            _topic.Text = topic;
            var server = PhoneRelayPrefs.Server(d);
            _link.Text = PhoneRelay.SubscribeLink(server, topic);
            _qr.Show(_link.Text);
            var host = PhoneRelay.ServerUrl(server)?.Host ?? "not set";
            _server.Text = host + (SettingsSeams.Extras.PhoneHasToken ? " · with a token" : "");
            _when.IsEnabled = enabled;
            _command.IsEnabled = enabled;
            _test.IsEnabled = enabled && SettingsSeams.Extras.Available;
        }
        finally { _reloading = false; }
    }

    private void ToggleOn()
    {
        if (_reloading) return;
        PhoneRelayPrefs.SetEnabled(SurfacePrefs.Shared, _on.On);
        if (!_on.On) _result.Text = Untested;
        Commit();
    }

    private void WhenChanged()
    {
        if (_reloading || !SettingsChrome.TrySelected(_when, out PhoneRelay.When w)) return;
        PhoneRelayPrefs.SetWhen(SurfacePrefs.Shared, w);
        Commit();
    }

    private void ToggleCommand()
    {
        if (_reloading) return;
        PhoneRelayPrefs.SetDetail(SurfacePrefs.Shared,
            _command.On ? PhoneRelay.Detail.Full : PhoneRelay.Detail.Private);
        Commit();
    }

    private void CopyTopic() => Copy(PhoneRelayPrefs.Topic(SurfacePrefs.Shared));

    private void CopyLink() => Copy(_link.Text);

    private static void Copy(string text)
    {
        if (text.Length == 0) return;
        try { Clipboard.SetText(text); } catch { /* clipboard busy: the click did nothing */ }
    }

    private void NewTopic()
    {
        if (!DecisionsChrome.Confirm(this, "Start a new topic?",
                "Do this if the topic was seen by anyone else. The phone stops receiving until you "
                + "subscribe it to the new one.\n\nStart a new topic?", "New Topic", "Cancel")) return;
        PhoneRelayPrefs.RegenerateTopic(SurfacePrefs.Shared);
        Commit();
    }

    private void ChangeServer()
    {
        var dialog = new ServerDialog(PhoneRelayPrefs.Server(SurfacePrefs.Shared), SettingsSeams.Extras.PhoneHasToken)
        {
            Owner = Window.GetWindow(this),
        };
        if (dialog.ShowDialog() != true) return;
        if (dialog.RemoveToken)
        {
            SettingsSeams.Extras.SetPhoneToken(null);
            Commit();
            return;
        }
        var raw = dialog.Server.Length == 0 ? PhoneRelay.DefaultServer : dialog.Server;
        if (PhoneRelay.ServerUrl(raw) is null)
        {
            _result.Text = ExtrasPrefs.BadServer;
            return;
        }
        PhoneRelayPrefs.SetServer(SurfacePrefs.Shared, raw);
        if (dialog.Token.Length > 0) SettingsSeams.Extras.SetPhoneToken(dialog.Token);
        Commit();
    }

    private void SendTest()
    {
        _result.Text = "Sent. Tap “Tap to confirm” on the phone…";
        _test.IsEnabled = false;
        SettingsSeams.Extras.PhoneSendTest(sentence => Dispatcher.BeginInvoke(() =>
        {
            _result.Text = sentence;
            _test.IsEnabled = PhoneRelayPrefs.Enabled(SurfacePrefs.Shared) && SettingsSeams.Extras.Available;
            Changed?.Invoke();
        }));
    }

    private void Commit()
    {
        SettingsSeams.Extras.PhoneRequestsChanged();
        Reload();
        Changed?.Invoke();
    }

    /// The NSAlert with two fields, as a small modal window: the token box is a
    /// PasswordBox and its text never lands in settings.json.
    private sealed class ServerDialog : Window
    {
        private readonly TextBox _server;
        private readonly PasswordBox _token = new() { Width = 300, Margin = new Thickness(0, 6, 0, 0) };
        public string Server => _server.Text.Trim();
        public string Token => _token.Password.Trim();
        public bool RemoveToken { get; private set; }

        public ServerDialog(string server, bool hasToken)
        {
            Title = "ntfy server";
            SizeToContent = SizeToContent.WidthAndHeight;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;
            _server = new TextBox { Text = server, Width = 300 };
            _token.ToolTip = hasToken ? "Token saved — type to replace" : "Access token (optional)";

            var text = SettingsChrome.Caption("https, or http on your own network. A server of your own with an "
                                              + "access token keeps the topic from being the only key. The token "
                                              + "is kept in Windows Credential Manager.");
            text.TextWrapping = TextWrapping.Wrap;
            text.MaxWidth = 300;
            var save = new Button { Content = "Save", IsDefault = true, MinWidth = 72, Margin = new Thickness(6, 0, 0, 0) };
            save.Click += (_, _) => DialogResult = true;
            var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 72, Margin = new Thickness(6, 0, 0, 0) };
            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 12, 0, 0),
            };
            if (hasToken)
            {
                var remove = new Button { Content = "Remove Token", MinWidth = 72 };
                remove.Click += (_, _) => { RemoveToken = true; DialogResult = true; };
                buttons.Children.Add(remove);
            }
            buttons.Children.Add(cancel);
            buttons.Children.Add(save);

            var stack = new StackPanel { Margin = new Thickness(16) };
            stack.Children.Add(text);
            stack.Children.Add(new Label { Content = "Server", Padding = new Thickness(0, 8, 0, 2) });
            stack.Children.Add(_server);
            stack.Children.Add(new Label { Content = "Access token (optional)", Padding = new Thickness(0, 8, 0, 2) });
            stack.Children.Add(_token);
            stack.Children.Add(buttons);
            Content = stack;
            Loaded += (_, _) => _server.Focus();
        }
    }

    /// The subscribe link as a QR code: black on white whatever the theme (a phone
    /// camera reads dark modules on light), a four-module quiet zone, every module
    /// snapped to whole device pixels. Collapsed when there is no link or it is too long
    /// for the encoder; the text beside it still carries it.
    private sealed class QrView : FrameworkElement
    {
        private const int Quiet = 4;
        private const double Side = 132;
        private QrCode? _code;

        public QrView()
        {
            Width = Side;
            Height = Side;
            SnapsToDevicePixels = true;
            RenderOptions.SetEdgeMode(this, EdgeMode.Aliased);
            Visibility = Visibility.Collapsed;
        }

        public void Show(string link)
        {
            _code = string.IsNullOrEmpty(link) ? null : QrCode.Encode(link);
            Visibility = _code is null ? Visibility.Collapsed : Visibility.Visible;
            ToolTip = _code is null ? null : "Scan with your phone's camera or the ntfy app";
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            if (_code is not { } q) return;
            var cells = q.Size + 2 * Quiet;
            var scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
            // Whole device pixels per module, so no module blurs into its neighbour.
            var module = Math.Max(1, Math.Floor(Side * scale / cells)) / scale;
            var drawn = module * cells;
            var origin = Math.Round((Side - drawn) / 2 * scale) / scale;
            dc.DrawRectangle(Brushes.White, null, new Rect(origin, origin, drawn, drawn));
            var geometry = new StreamGeometry();
            using (var g = geometry.Open())
                for (var y = 0; y < q.Size; y++)
                    for (var x = 0; x < q.Size; x++)
                    {
                        if (!q[y, x]) continue;
                        var left = origin + (x + Quiet) * module;
                        var top = origin + (y + Quiet) * module;
                        g.BeginFigure(new Point(left, top), true, true);
                        g.LineTo(new Point(left + module, top), false, false);
                        g.LineTo(new Point(left + module, top + module), false, false);
                        g.LineTo(new Point(left, top + module), false, false);
                    }
            geometry.Freeze();
            dc.DrawGeometry(Brushes.Black, null, geometry);
        }
    }
}

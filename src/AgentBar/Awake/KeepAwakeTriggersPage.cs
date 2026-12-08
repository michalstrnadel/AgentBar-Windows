using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AgentBar.Core.Awake;
using Microsoft.Win32;
using AgentBar.Surfaces;

namespace AgentBar.Awake;

/// Settings ▸ Awake Triggers: when Keep PC Awake starts by itself, and when it pauses or
/// stops by itself. Every trigger is off until switched on here — the one place a
/// trigger can come from (CLAUDE.md rule 2). The Settings window hosts it.
public sealed class KeepAwakeTriggersPage : UserControl
{
    /// Fired after a control wrote a preference.
    public event Action? Changed;

    private readonly AwakeSwitch agentsBox;
    private readonly AwakeSwitch chargerBox;
    private readonly AwakeSwitch displayBox;
    private readonly AwakeSwitch askingBox;
    private readonly FrameworkElement askingRow;
    private readonly StackPanel appList = new();
    private readonly AwakeSwitch batteryBox;
    private readonly ComboBox floorPopup;
    private readonly AwakeSwitch lowPowerBox;
    private readonly AwakeSwitch sleepBox;
    private bool reloading;

    public KeepAwakeTriggersPage()
    {
        agentsBox = SettingsChrome.Toggle("When an agent starts working", TriggersChanged);
        chargerBox = SettingsChrome.Toggle("While plugged in", TriggersChanged);
        displayBox = SettingsChrome.Toggle("While an external display is connected", TriggersChanged);
        askingBox = SettingsChrome.Toggle("While an app asks the PC to stay awake", TriggersChanged);

        batteryBox = SettingsChrome.Toggle("Pause on battery", () =>
        {
            KeepAwakePrefs.SetBatteryGuard(batteryBox!.On);
            AfterChange();
        });
        floorPopup = SettingsChrome.Popup(
            KeepAwakePrefs.FloorChoices.Select(p => (p >= KeepAwakePolicy.AnyBattery ? "Always" : $"Below {p}%", p)), () =>
            {
                if (reloading) return;
                KeepAwakePrefs.SetBatteryFloor(SettingsChrome.Selected<int>(floorPopup!));
                AfterChange();
            });
        lowPowerBox = SettingsChrome.Toggle("Pause in Battery Saver", () =>
        {
            KeepAwakePrefs.SetPauseInLowPower(lowPowerBox!.On);
            AfterChange();
        });
        sleepBox = SettingsChrome.Toggle("Sleep when the agents are done", () =>
        {
            KeepAwakePrefs.SetSleepWhenDone(sleepBox!.On);
            AfterChange();
        });

        var add = SettingsChrome.SmallButton("Add App…", AddApp);
        var apps = new StackPanel();
        apps.Children.Add(SettingsChrome.Line(SettingsChrome.Title("While these apps run"), add));
        appList.Margin = new Thickness(0, SettingsChrome.Space.Tight, 0, 0);
        apps.Children.Add(appList);

        // Windows names the apps asking only to an elevated process (`AppSleepRequestsProbe`):
        // the row is shown only where the trigger can work.
        askingRow = SettingsChrome.Row("While an app asks the PC to stay awake", "An export, a download, a backup.", askingBox);

        var page = new StackPanel();
        page.Children.Add(SettingsChrome.Header("Start by itself. Turning the cup off snoozes a trigger until it goes away."));
        page.Children.Add(SettingsChrome.Card(
            SettingsChrome.Row("When an agent starts working", "Awake while one works, asleep five minutes after.", agentsBox),
            SettingsChrome.Row("While plugged in", chargerBox),
            SettingsChrome.Row("While an external display is connected", displayBox),
            askingRow,
            SettingsChrome.CustomRow(apps)));
        page.Children.Add(SettingsChrome.Header("Pause or stop by itself."));
        page.Children.Add(SettingsChrome.Card(
            SettingsChrome.Row("Pause on battery", "Plugging in picks it up again.", SettingsChrome.Horizontal(floorPopup, batteryBox)),
            SettingsChrome.Row("Pause in Battery Saver", lowPowerBox),
            SettingsChrome.Row("Sleep when the agents are done",
                            "Once they finish, you've been away five minutes and no app asks to stay awake.", sleepBox)));
        Content = page;
        Loaded += (_, _) => Reload();
    }

    public void Reload()
    {
        reloading = true;
        try
        {
            var t = KeepAwakePrefs.Triggers();
            agentsBox.On = t.Agents;
            chargerBox.On = t.Charger;
            displayBox.On = t.Display;
            askingBox.On = t.Asking;
            SettingsChrome.Show(askingRow, AppSleepRequestsProbe.CanName || t.Asking);
            appList.Children.Clear();
            appList.Visibility = t.Apps.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            foreach (var id in t.Apps) appList.Children.Add(AppRow(id));

            var s = KeepAwakePrefs.Settings();
            batteryBox.On = s.BatteryGuard;
            SettingsChrome.Select(floorPopup, s.BatteryFloor);
            floorPopup.IsEnabled = s.BatteryGuard;
            lowPowerBox.On = s.PauseInLowPower;
            sleepBox.On = s.SleepWhenDone;
        }
        finally
        {
            reloading = false;
        }
    }

    private FrameworkElement AppRow(string path)
    {
        var name = KeepAwakeTriggerWatch.AppName(path);
        var icon = new Image { Width = 18, Height = 18, Source = Icon(path) };
        var label = SettingsChrome.Title(name, 12.5);
        label.ToolTip = path;
        var remove = new Button
        {
            Content = "−", // minus
            Width = 20,
            Height = 20,
            Padding = new Thickness(0),
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            Foreground = SettingsChrome.Secondary,
            FontSize = 14,
        };
        AutomationProperties.SetName(remove, $"Remove {name}");
        remove.Click += (_, _) => RemoveApp(path);
        return SettingsChrome.Horizontal(icon, label, remove);
    }

    /// The exe's small shell icon, or none.
    private static ImageSource? Icon(string path)
    {
        if (!File.Exists(path)) return null;
        var info = new AwakeNative.SHFILEINFO();
        var r = AwakeNative.SHGetFileInfo(path, 0, ref info, (uint)System.Runtime.InteropServices.Marshal.SizeOf(info),
                                          AwakeNative.SHGFI_ICON | AwakeNative.SHGFI_SMALLICON);
        if (r == IntPtr.Zero || info.hIcon == IntPtr.Zero) return null;
        try
        {
            var source = Imaging.CreateBitmapSourceFromHIcon(info.hIcon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            source.Freeze();
            return source;
        }
        finally
        {
            AwakeNative.DestroyIcon(info.hIcon);
        }
    }

    // MARK: - Actions

    private void TriggersChanged()
    {
        if (reloading) return;
        Save(KeepAwakePrefs.Triggers() with
        {
            Agents = agentsBox.On,
            Charger = chargerBox.On,
            Display = displayBox.On,
            Asking = askingBox.On,
        });
    }

    private void AddApp()
    {
        var panel = new OpenFileDialog
        {
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Filter = "Apps (*.exe)|*.exe",
            Multiselect = true,
            Title = "Keep the PC awake while these apps are running.",
        };
        if (panel.ShowDialog(Window.GetWindow(this)) != true) return;
        var t = KeepAwakePrefs.Triggers();
        var apps = t.Apps.ToList();
        foreach (var file in panel.FileNames)
            if (!apps.Contains(file, StringComparer.OrdinalIgnoreCase)) apps.Add(file);
        Save(t with { Apps = apps });
    }

    private void RemoveApp(string path)
    {
        var t = KeepAwakePrefs.Triggers();
        Save(t with { Apps = t.Apps.Where(a => !string.Equals(a, path, StringComparison.OrdinalIgnoreCase)).ToList() });
    }

    private void Save(KeepAwakeTriggerSettings t)
    {
        KeepAwakePrefs.SetTriggers(t);
        AfterChange();
    }

    private void AfterChange()
    {
        if (reloading) return;
        KeepAwake.Shared.SettingsChanged();
        Reload();
        Changed?.Invoke();
    }
}

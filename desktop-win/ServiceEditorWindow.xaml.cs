using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;
using WorkflowBoard.Core.Services;

namespace WorkflowBoard;

public partial class ServiceEditorWindow : Window
{
    readonly AppHost _host;
    readonly ObservableCollection<ServiceDef> _items = new();
    ServiceDef? _current;

    public ServiceEditorWindow(AppHost host)
    {
        InitializeComponent();
        _host = host;
        ServiceList.ItemsSource = _items;
        LoadFromDisk();
        SourceInitialized += (_, _) => ThemeManager.ApplyChrome(new WindowInteropHelper(this).Handle);
        AppIcon.Apply(this);
        ThemeManager.Changed += OnThemeChanged;
        Closed += (_, _) => ThemeManager.Changed -= OnThemeChanged;
    }

    void LoadFromDisk()
    {
        _items.Clear();
        foreach (var def in _host.Services.Load())
            _items.Add(Clone(def));
        SetHint(_host.ServicesLocation.Exists
            ? "保存将原子写回 " + _host.ServicesLocation.Path
            : _host.ServicesHint);
        SyncEmptyHint();
        if (_items.Count > 0) ServiceList.SelectedIndex = 0;
    }

    void ServiceList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        CommitCurrent();
        _current = ServiceList.SelectedItem as ServiceDef;
        Bind(_current);
    }

    void Add_Click(object sender, RoutedEventArgs e)
    {
        CommitCurrent();
        var def = new ServiceDef { Key = "service-" + (_items.Count + 1), Name = "新服务" };
        _items.Add(def);
        ServiceList.SelectedItem = def;
        SyncEmptyHint();
    }

    void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (_current is null) return;
        var gone = _current;
        _current = null;
        _items.Remove(gone);
        Bind(null);
        SyncEmptyHint();
        if (_items.Count > 0) ServiceList.SelectedIndex = 0;
    }

    void Import_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Filter = "JSON|*.json|所有文件|*.*",
            Title = "导入 services.json",
        };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            var loaded = new ServiceConfig().Load(dlg.FileName);
            _items.Clear();
            foreach (var def in loaded) _items.Add(Clone(def));
            SetHint("已导入，点击保存后写入本机 services.json", success: true);
            SyncEmptyHint();
            if (_items.Count > 0) ServiceList.SelectedIndex = 0;
        }
        catch (Exception ex)
        {
            SetHint("导入失败：" + ex.Message, error: true);
        }
    }

    void Save_Click(object sender, RoutedEventArgs e)
    {
        CommitCurrent();
        try
        {
            var path = _host.ServicesLocation.Path;
            ServiceConfigWriter.Save(path, _items.ToList());
            SetHint("已保存", success: true);
        }
        catch (Exception ex)
        {
            SetHint("保存失败：" + ex.Message, error: true);
        }
    }

    void Close_Click(object sender, RoutedEventArgs e) => Close();

    void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
            return;
        }
        if (e.Key != Key.Enter) return;
        if (Keyboard.FocusedElement is TextBox { AcceptsReturn: true }) return;
        e.Handled = true;
        Save_Click(this, new RoutedEventArgs());
    }

    void SyncEmptyHint()
    {
        EmptyListHint.Visibility = _items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    void SetHint(string text, bool error = false, bool success = false)
    {
        HintText.Text = text;
        if (error)
        {
            HintCapsule.Background = (Brush)FindResource("UiDangerSoft");
            HintText.Foreground = (Brush)FindResource("UiDanger");
            return;
        }
        if (success)
        {
            HintCapsule.Background = (Brush)FindResource("UiWfDoneSoft");
            HintText.Foreground = (Brush)FindResource("UiSuccess");
            return;
        }
        HintCapsule.Background = (Brush)FindResource("UiCard");
        HintText.Foreground = (Brush)FindResource("UiTextMuted");
    }

    void Bind(ServiceDef? def)
    {
        KeyBox.Text = def?.Key ?? "";
        NameBox.Text = def?.Name ?? "";
        DescBox.Text = def?.Description ?? "";
        GroupBox.Text = def?.Group ?? "";
        PortBox.Text = def is null ? "" : def.Port.ToString();
        DirBox.Text = def?.Dir ?? "";
        CmdBox.Text = def?.Cmd ?? "";
        StopBox.Text = def?.StopCmd ?? "";
        DepsBox.Text = def is null ? "" : string.Join(",", def.Deps);
        EnvBox.Text = def is null ? "" : string.Join(Environment.NewLine, def.Env.Select(kv => kv.Key + "=" + kv.Value));
    }

    void CommitCurrent()
    {
        if (_current is null) return;
        _current.Key = KeyBox.Text.Trim();
        _current.Name = string.IsNullOrWhiteSpace(NameBox.Text) ? _current.Key : NameBox.Text.Trim();
        _current.Description = DescBox.Text.Trim();
        _current.Group = GroupBox.Text.Trim();
        _current.Port = int.TryParse(PortBox.Text.Trim(), out var port) ? port : 0;
        _current.Dir = DirBox.Text.Trim();
        _current.Cmd = CmdBox.Text.Trim();
        _current.StopCmd = StopBox.Text.Trim();
        _current.Deps = DepsBox.Text.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(s => s.Trim())
            .Where(s => s.Length > 0)
            .ToList();
        _current.Env = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in EnvBox.Text.Replace("\r\n", "\n").Split('\n'))
        {
            var idx = line.IndexOf('=');
            if (idx <= 0) continue;
            _current.Env[line.Substring(0, idx).Trim()] = line.Substring(idx + 1);
        }
        ServiceList.Items.Refresh();
    }

    static ServiceDef Clone(ServiceDef s) => new()
    {
        Key = s.Key,
        Name = s.Name,
        Description = s.Description,
        Group = s.Group,
        Port = s.Port,
        Dir = s.Dir,
        Cmd = s.Cmd,
        StopCmd = s.StopCmd,
        StartTimeoutSec = s.StartTimeoutSec,
        Env = new Dictionary<string, string>(s.Env, StringComparer.Ordinal),
        Deps = s.Deps.ToList(),
    };

    void OnThemeChanged() => ThemeManager.ApplyChrome(new WindowInteropHelper(this).Handle);
}

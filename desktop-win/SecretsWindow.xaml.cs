using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using WorkflowBoard.Core.Secrets;

namespace WorkflowBoard;

/// <summary>
/// 托盘「密钥配置」：Cursor 会话和多个可命名网关 key。
/// 只写本机 DPAPI 文件。界面异常与状态文案不含密钥明文。
/// </summary>
public partial class SecretsWindow : Window
{
    const int MaxKeys = 12;

    readonly SecretStore _store;
    readonly Action _onSaved;
    readonly ObservableCollection<GatewayKeyDraft> _keys = new();
    string _existingCursor = "";
    bool _fromEnv;

    public SecretsWindow(SecretStore store, Action onSaved)
    {
        InitializeComponent();
        _store = store;
        _onSaved = onSaved;
        KeyList.ItemsSource = _keys;
        Loaded += async (_, _) => await LoadSecretsAsync();
        SourceInitialized += (_, _) => ThemeManager.ApplyChrome(new WindowInteropHelper(this).Handle);
        AppIcon.Apply(this);
        ThemeManager.Changed += OnThemeChanged;
        Closed += (_, _) => ThemeManager.Changed -= OnThemeChanged;
    }

    public bool Saved { get; private set; }
    public string SaveSummary { get; private set; } = "";

    async Task LoadSecretsAsync()
    {
        try
        {
            var payload = await _store.GetAsync();
            _fromEnv = payload.Source == "env";
            _existingCursor = payload.CursorSessionToken ?? "";
            CursorHint.Text = _existingCursor.Length > 0
                ? "已配置。留空表示不修改；勾选下方可清除。"
                : "WorkosCursorSessionToken 原值。留空表示不修改。";
            _keys.Clear();
            foreach (var key in payload.GatewayKeys)
            {
                _keys.Add(new GatewayKeyDraft
                {
                    Id = string.IsNullOrWhiteSpace(key.Id) ? Guid.NewGuid().ToString("n") : key.Id,
                    Name = key.Name ?? "",
                    ExistingKey = key.Key ?? "",
                });
            }
            if (_keys.Count == 0) _keys.Add(new GatewayKeyDraft());
            SetStatus(_fromEnv
                ? "已从 .env 读入。保存后写入本机加密文件，之后以该文件为准。"
                : "密钥只存在这台电脑的用户目录，加密保存，不会出现在日志或接口明文里。");
        }
        catch (SecretStoreException ex)
        {
            SetStatus(ex.Message, error: true);
            SaveButton.IsEnabled = false;
        }
        catch (Exception)
        {
            SetStatus("本机密钥无法读取", error: true);
            SaveButton.IsEnabled = false;
        }
    }

    void AddKey_Click(object sender, RoutedEventArgs e)
    {
        if (_keys.Count >= MaxKeys)
        {
            SetStatus("最多 12 个网关密钥", error: true);
            return;
        }
        _keys.Add(new GatewayKeyDraft());
    }

    void RemoveKey_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: GatewayKeyDraft draft })
            _keys.Remove(draft);
    }

    void CaptureKeyPasswords()
    {
        foreach (var box in FindVisualChildren<PasswordBox>(KeyList))
        {
            if (box.Tag is GatewayKeyDraft draft)
                draft.NewKey = box.Password;
        }
    }

    static IEnumerable<T> FindVisualChildren<T>(DependencyObject parent) where T : DependencyObject
    {
        var count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent);
        for (var i = 0; i < count; i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(parent, i);
            if (child is T match) yield return match;
            foreach (var nested in FindVisualChildren<T>(child))
                yield return nested;
        }
    }

    void KeyPassword_Changed(object sender, RoutedEventArgs e)
    {
        if (sender is PasswordBox box && box.Tag is GatewayKeyDraft draft)
            draft.NewKey = box.Password;
    }

    async void Save_Click(object sender, RoutedEventArgs e)
    {
        CaptureKeyPasswords();
        var typed = CursorBox.Password.Trim();
        var token = ClearCursor.IsChecked == true
            ? ""
            : (typed.Length > 0 ? typed : _existingCursor);
        if (token.Contains('\r') || token.Contains('\n'))
        {
            SetStatus("Cursor 会话不能含换行", error: true);
            return;
        }

        var keys = new List<SecretGatewayKey>();
        var auto = 0;
        foreach (var draft in _keys)
        {
            var key = draft.NewKey.Length > 0 ? draft.NewKey.Trim() : draft.ExistingKey;
            var name = (draft.Name ?? "").Trim();
            if (key.Length == 0 && name.Length == 0) continue;
            if (key.Length == 0)
            {
                SetStatus("网关密钥不能为空", error: true);
                return;
            }
            if (key.Contains('\r') || key.Contains('\n') || key.Contains('\0'))
            {
                SetStatus("密钥不能含换行", error: true);
                return;
            }
            if (name.Length == 0) name = "网关" + (++auto);
            if (name.Length > 40) name = name.Substring(0, 40);
            keys.Add(new SecretGatewayKey
            {
                Id = string.IsNullOrWhiteSpace(draft.Id) ? Guid.NewGuid().ToString("n") : draft.Id,
                Name = name,
                Key = key,
            });
        }
        if (keys.Count > MaxKeys)
        {
            SetStatus("最多 12 个网关密钥", error: true);
            return;
        }

        try
        {
            await _store.WriteAsync(new SecretPayload
            {
                CursorSessionToken = token,
                GatewayKeys = keys,
            });
            _store.ClearCache();
            _onSaved();
        }
        catch (SecretStoreException ex)
        {
            SetStatus(ex.Message, error: true);
            return;
        }
        catch (Exception)
        {
            SetStatus("本机密钥无法写入", error: true);
            return;
        }

        _existingCursor = "";
        CursorBox.Password = "";
        foreach (var draft in _keys)
        {
            draft.NewKey = "";
            draft.ExistingKey = "";
        }
        Saved = true;
        SaveSummary = "密钥已保存";
        Close();
    }

    void Close_Click(object sender, RoutedEventArgs e) => Close();

    void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState != MouseButtonState.Pressed) return;
        try { DragMove(); }
        catch (InvalidOperationException) { }
    }

    void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
            return;
        }
        if (e.Key == Key.Enter && SaveButton.IsEnabled)
        {
            e.Handled = true;
            Save_Click(SaveButton, new RoutedEventArgs());
        }
    }

    void Window_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled) return;
        var scroll = FindVisualChildren<ScrollViewer>(this).FirstOrDefault();
        if (scroll is null || scroll.IsMouseOver) return;
        scroll.ScrollToVerticalOffset(scroll.VerticalOffset - e.Delta);
        e.Handled = true;
    }

    void SetStatus(string text, bool error = false)
    {
        StatusText.Text = text;
        StatusCapsule.Background = (Brush)FindResource(error ? "UiDangerSoft" : "UiTonal");
        StatusText.Foreground = (Brush)FindResource(error ? "UiDanger" : "UiTextMuted");
    }

    void OnThemeChanged() => ThemeManager.ApplyChrome(new WindowInteropHelper(this).Handle);
}

public sealed class GatewayKeyDraft : INotifyPropertyChanged
{
    string _name = "";

    public string Id { get; set; } = Guid.NewGuid().ToString("n");

    public string Name
    {
        get => _name;
        set
        {
            if (_name == value) return;
            _name = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Name)));
        }
    }

    public string ExistingKey { get; set; } = "";
    public string NewKey { get; set; } = "";
    public string KeyHint => ExistingKey.Length > 0 ? "已保存，留空不改" : "sk-…";

    public event PropertyChangedEventHandler? PropertyChanged;
}

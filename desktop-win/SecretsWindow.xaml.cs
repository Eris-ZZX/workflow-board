using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace WorkflowBoard;

/// <summary>
/// 托盘「密钥配置」：Cursor 会话和多个可命名网关 key。
/// 只写本机 DPAPI 文件，再通知服务重读。请求体不带密钥。
/// </summary>
public partial class SecretsWindow : Window
{
    private const int MaxKeys = 12;

    private readonly BoardClient _client;
    private readonly string? _repoRoot;
    private readonly CancellationTokenSource _cts = new();
    private readonly ObservableCollection<GatewayKeyDraft> _keys = new();
    private string _existingCursor = "";
    private bool _fromEnv;

    public SecretsWindow(BoardClient client, string? repoRoot)
    {
        InitializeComponent();
        _client = client;
        _repoRoot = repoRoot;
        KeyList.ItemsSource = _keys;
        Loaded += (_, _) => LoadSecrets();
        Closing += (_, _) =>
        {
            if (!_cts.IsCancellationRequested) _cts.Cancel();
        };
    }

    public bool Saved { get; private set; }
    public string SaveSummary { get; private set; } = "";

    private void LoadSecrets()
    {
        try
        {
            SecretPayload payload;
            if (SecretStore.Exists)
            {
                payload = SecretStore.Read();
                _fromEnv = false;
            }
            else
            {
                payload = SecretStore.ReadEnv(_repoRoot);
                _fromEnv = payload.CursorSessionToken.Length > 0 || payload.GatewayKeys.Count > 0;
            }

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
            StatusText.Text = _fromEnv
                ? "已从 .env 读入。保存后写入本机加密文件，之后以该文件为准。"
                : "密钥只存在这台电脑的用户目录，加密保存，不会发到接口明文里。";
        }
        catch (SecretStoreException ex)
        {
            StatusText.Text = ex.Message;
            SaveButton.IsEnabled = false;
        }
    }

    private void AddKey_Click(object sender, RoutedEventArgs e)
    {
        if (_keys.Count >= MaxKeys)
        {
            StatusText.Text = "最多 12 个网关密钥";
            return;
        }
        _keys.Add(new GatewayKeyDraft());
    }

    private void RemoveKey_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: GatewayKeyDraft draft })
            _keys.Remove(draft);
    }

    private void CaptureKeyPasswords()
    {
        foreach (var box in FindVisualChildren<PasswordBox>(KeyList))
        {
            if (box.Tag is GatewayKeyDraft draft)
                draft.NewKey = box.Password;
        }
    }

    private static IEnumerable<T> FindVisualChildren<T>(DependencyObject parent) where T : DependencyObject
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

    private void KeyPassword_Changed(object sender, RoutedEventArgs e)
    {
        if (sender is PasswordBox box && box.Tag is GatewayKeyDraft draft)
            draft.NewKey = box.Password;
    }

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        CaptureKeyPasswords();
        var typed = CursorBox.Password.Trim();
        var token = ClearCursor.IsChecked == true
            ? ""
            : (typed.Length > 0 ? typed : _existingCursor);
        if (token.Contains('\r') || token.Contains('\n'))
        {
            StatusText.Text = "Cursor 会话不能含换行";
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
                StatusText.Text = "网关密钥不能为空";
                return;
            }
            if (key.Contains('\r') || key.Contains('\n') || key.Contains('\0'))
            {
                StatusText.Text = "密钥不能含换行";
                return;
            }
            if (name.Length == 0) name = "网关" + (++auto);
            if (name.Length > 40) name = name[..40];
            keys.Add(new SecretGatewayKey
            {
                Id = string.IsNullOrWhiteSpace(draft.Id) ? Guid.NewGuid().ToString("n") : draft.Id,
                Name = name,
                Key = key,
            });
        }
        if (keys.Count > MaxKeys)
        {
            StatusText.Text = "最多 12 个网关密钥";
            return;
        }

        try
        {
            SecretStore.Save(new SecretPayload
            {
                CursorSessionToken = token,
                GatewayKeys = keys,
            });
        }
        catch (SecretStoreException ex)
        {
            StatusText.Text = ex.Message;
            return;
        }
        catch (Exception)
        {
            StatusText.Text = "本机密钥无法写入";
            return;
        }

        var reloaded = false;
        try
        {
            reloaded = await _client.ReloadSecretsAsync(_cts.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception)
        {
            reloaded = false;
        }

        _existingCursor = "";
        CursorBox.Password = "";
        foreach (var draft in _keys)
        {
            draft.NewKey = "";
            draft.ExistingKey = "";
        }
        Saved = true;
        SaveSummary = reloaded ? "密钥已保存" : "密钥已保存，服务下次请求会重读";
        Close();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState != MouseButtonState.Pressed) return;
        try
        {
            DragMove();
        }
        catch (InvalidOperationException)
        {
            // 鼠标在拖动真正开始前已抬起。
        }
    }

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        Close();
    }
}

public sealed class GatewayKeyDraft : INotifyPropertyChanged
{
    private string _name = "";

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

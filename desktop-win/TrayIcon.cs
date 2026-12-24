using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using WinForms = System.Windows.Forms;

namespace WorkflowBoard;

/// <summary>
/// 托盘图标与菜单。关窗只隐藏到托盘，只有菜单「退出」才真正结束进程。
/// 图标在内存里画（32×32 浅色圆角底 + 五行状态色条），不依赖外部 .ico 资源。
/// </summary>
internal sealed class TrayIcon : IDisposable
{
    readonly WinForms.NotifyIcon _icon;
    readonly WinForms.ContextMenuStrip _menu;
    readonly WinForms.ToolStripMenuItem _showHide;
    readonly WinForms.ToolStripMenuItem _dockLeft;
    readonly WinForms.ToolStripMenuItem _dockRight;
    readonly WinForms.ToolStripMenuItem _autoStart;
    readonly WinForms.ToolStripMenuItem _theme;

    Func<string> _visibilityLabel = () => "显示贴边条";
    bool _dockedLeftActive;
    bool _dockedRightActive;

    internal TrayIcon(
        Action toggleVisible,
        Action openMain,
        Action openServices,
        Action dockLeft,
        Action dockRight,
        Action refresh,
        Action configureRepos,
        Action configureSecrets,
        Action exit,
        Action toggleAutoStart,
        Action toggleTheme)
    {
        _menu = new WinForms.ContextMenuStrip
        {
            ShowImageMargin = false,
            Renderer = ThemeMenuRenderer.Instance,
            Font = new Font("Microsoft YaHei UI", 9f),
        };

        _showHide = new WinForms.ToolStripMenuItem("显示贴边条", null, (_, _) => toggleVisible());
        _dockLeft = new WinForms.ToolStripMenuItem("贴左边", null, (_, _) => dockLeft());
        _dockRight = new WinForms.ToolStripMenuItem("贴右边", null, (_, _) => dockRight());
        _autoStart = new WinForms.ToolStripMenuItem("开机自启", null, (_, _) => toggleAutoStart());
        _theme = new WinForms.ToolStripMenuItem("切换浅色/深色主题", null, (_, _) => toggleTheme());

        _menu.Items.AddRange(new WinForms.ToolStripItem[]
        {
            new WinForms.ToolStripMenuItem("打开主窗口", null, (_, _) => openMain()),
            new WinForms.ToolStripMenuItem("打开端口服务", null, (_, _) => openServices()),
            _showHide,
            new WinForms.ToolStripSeparator(),
            _dockLeft,
            _dockRight,
            new WinForms.ToolStripSeparator(),
            new WinForms.ToolStripMenuItem("立即刷新", null, (_, _) => refresh()),
            _theme,
            new WinForms.ToolStripMenuItem("配置跟踪仓…", null, (_, _) => configureRepos()),
            new WinForms.ToolStripMenuItem("密钥配置…", null, (_, _) => configureSecrets()),
            _autoStart,
            new WinForms.ToolStripSeparator(),
            new WinForms.ToolStripMenuItem("退出", null, (_, _) => exit()),
        });
        ApplyTheme();

        _menu.Opening += (_, _) =>
        {
            _showHide.Text = _visibilityLabel();
            _autoStart.Text = AutoStart.IsEnabled() ? "开机自启  ✓" : "开机自启";
            _dockLeft.Text = _dockedLeftActive ? "贴左边  ✓" : "贴左边";
            _dockRight.Text = _dockedRightActive ? "贴右边  ✓" : "贴右边";
            _theme.Text = ThemeManager.IsDark ? "切换浅色主题" : "切换深色主题";
            _autoStart.Checked = false;
            _dockLeft.Checked = false;
            _dockRight.Checked = false;
        };

        _icon = new WinForms.NotifyIcon
        {
            Icon = CreateIcon(),
            Text = "Workflow Board",
            Visible = true,
            ContextMenuStrip = _menu,
        };
        _icon.MouseClick += (_, e) =>
        {
            if (e.Button != WinForms.MouseButtons.Left) return;
            if (_menu.Visible) return;
            openMain();
        };
    }

    internal void BindVisibilityLabel(Func<string> label) => _visibilityLabel = label;

    internal void SetDockState(bool docked, bool dockedRight)
    {
        _dockedLeftActive = docked && !dockedRight;
        _dockedRightActive = docked && dockedRight;
    }

    internal void ApplyTheme()
    {
        var dark = ThemeManager.IsDark;
        _menu.BackColor = dark ? Color.FromArgb(0x24, 0x29, 0x34) : Color.FromArgb(0xFF, 0xFF, 0xFF);
        _menu.ForeColor = dark ? Color.FromArgb(0xE3, 0xE2, 0xE6) : Color.FromArgb(0x1B, 0x1B, 0x1F);
        ThemeMenuRenderer.Instance.Dark = dark;
        _menu.Invalidate();
    }

    static Icon CreateIcon()
    {
        const int size = 32;
        using var bmp = new Bitmap(size, size);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);

            using (var path = RoundedRect(new Rectangle(1, 1, size - 2, size - 2), 7))
            using (var bg = new SolidBrush(Color.FromArgb(255, 0xED, 0xF2, 0xFA)))
            using (var stroke = new Pen(Color.FromArgb(255, 0xE1, 0xE2, 0xEC)))
            {
                g.FillPath(bg, path);
                g.DrawPath(stroke, path);
            }

            var accents = new[]
            {
                Color.FromArgb(0x2E, 0x30, 0x36),
                Color.FromArgb(0x0B, 0x57, 0xD0),
                Color.FromArgb(0x45, 0x2B, 0x00),
                Color.FromArgb(0x38, 0x1E, 0x72),
                Color.FromArgb(0x8C, 0x1D, 0x18),
                Color.FromArgb(0x0A, 0x38, 0x18),
            };

            for (var i = 0; i < accents.Length; i++)
            {
                using var brush = new SolidBrush(accents[i]);
                g.FillRectangle(brush, 7, 4 + i * 4, 18, 3);
            }
        }

        var handle = bmp.GetHicon();
        try
        {
            using var tmp = Icon.FromHandle(handle);
            return (Icon)tmp.Clone();
        }
        finally
        {
            DestroyIcon(handle);
        }
    }

    static GraphicsPath RoundedRect(Rectangle r, int radius)
    {
        var d = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool DestroyIcon(IntPtr handle);

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
        _menu.Dispose();
    }

    sealed class ThemeMenuRenderer : WinForms.ToolStripProfessionalRenderer
    {
        internal static readonly ThemeMenuRenderer Instance = new();
        internal bool Dark { get; set; }

        Color MenuBg => Dark ? Color.FromArgb(0x24, 0x29, 0x34) : Color.FromArgb(0xFF, 0xFF, 0xFF);
        Color HoverBg => Dark ? Color.FromArgb(0x2B, 0x31, 0x3E) : Color.FromArgb(0xED, 0xF2, 0xFA);
        Color TextFg => Dark ? Color.FromArgb(0xE3, 0xE2, 0xE6) : Color.FromArgb(0x1B, 0x1B, 0x1F);
        Color Line => Dark ? Color.FromArgb(0x2F, 0x35, 0x42) : Color.FromArgb(0xE1, 0xE2, 0xEC);

        protected override void OnRenderToolStripBackground(WinForms.ToolStripRenderEventArgs e)
        {
            using var brush = new SolidBrush(MenuBg);
            e.Graphics.FillRectangle(brush, e.AffectedBounds);
        }

        protected override void OnRenderMenuItemBackground(WinForms.ToolStripItemRenderEventArgs e)
        {
            if (!e.Item.Selected) return;
            using var brush = new SolidBrush(HoverBg);
            e.Graphics.FillRectangle(brush, new Rectangle(Point.Empty, e.Item.Size));
        }

        protected override void OnRenderItemText(WinForms.ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = TextFg;
            base.OnRenderItemText(e);
        }

        protected override void OnRenderSeparator(WinForms.ToolStripSeparatorRenderEventArgs e)
        {
            var y = e.Item.Height / 2;
            using var pen = new Pen(Line);
            e.Graphics.DrawLine(pen, 8, y, e.Item.Width - 8, y);
        }
    }
}

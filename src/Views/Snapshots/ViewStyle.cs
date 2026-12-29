using System;
using System.Drawing;
using System.Windows.Forms;

namespace Nmea.Diagnostics;

internal sealed record ViewStyle(Color Surface, Color Background, Color Ink, Color Muted,
    Color Line, Color Accent, Color Tint, Color Warn, Color Error)
{
    internal static ViewStyle For(bool dark)
    {
        if (SystemInformation.HighContrast)
            return new(SystemColors.Window, SystemColors.Control, SystemColors.WindowText,
                SystemColors.WindowText, SystemColors.WindowText, SystemColors.HotTrack,
                SystemColors.Control, SystemColors.WindowText, SystemColors.WindowText);
        static Color C(int rgb) => Color.FromArgb(255, Color.FromArgb(rgb));
        return dark
            ? new(C(0x152E40), C(0x0F2231), C(0xE9F1F7), C(0xB0C4D5), C(0x304B5D),
                C(0x6BD9CD), C(0x204951), C(0xFFCC80), C(0xFF9C99))
            : new(Color.White, C(0xF1F5F9), C(0x10283D), C(0x50687B), C(0xD8E2EC),
                C(0x066165), C(0xE0F5F2), C(0x95540D), C(0xBB3737));
    }

    internal Color Level(Severity severity) => severity switch
    {
        Severity.Error => Error, Severity.Warning => Warn, _ => Accent
    };

    internal void StyleButton(Button button, bool selected = false)
    {
        button.BackColor = selected ? Tint : Surface;
        button.ForeColor = selected ? Accent : Ink;
        button.FlatAppearance.BorderColor = selected ? Accent : Line;
        button.FlatAppearance.MouseOverBackColor = Tint;
        button.FlatAppearance.MouseDownBackColor = Background;
    }
}

internal static class ViewUi
{
    // Windows paints disabled flat buttons with nearly black text even on a
    // dark surface. Keep native input, focus and high-contrast behavior.
    sealed class ToolButton : Button
    {
        protected override void OnPaint(PaintEventArgs e)
        {
            if(Enabled||SystemInformation.HighContrast||BackColor.GetBrightness()>.42f||FlatStyle!=FlatStyle.Flat||Image!=null)
            {base.OnPaint(e);return;}
            var g=e.Graphics;
            g.Clear(BackColor);
            var border=FlatAppearance.BorderColor;
            if(FlatAppearance.BorderSize>0 && !border.IsEmpty)
            {
                using var pen=new Pen(border);
                g.DrawRectangle(pen,0,0,Width-1,Height-1);
            }
            TextRenderer.DrawText(g,Text,Font,Rectangle.Inflate(ClientRectangle,-3,0),Color.FromArgb(141,163,180),
                TextFormatFlags.VerticalCenter|TextFormatFlags.HorizontalCenter|TextFormatFlags.SingleLine|TextFormatFlags.EndEllipsis|TextFormatFlags.NoPrefix);
        }
    }
    internal static Button Button(string name, string label, Action click, int width = 0)
    {
        var b = new ToolButton
        {
            Name = name, Text = label, AutoSize = width == 0, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            UseVisualStyleBackColor = false, Margin = new Padding(0, 0, 7, 0),
            MinimumSize = new Size(width, 31), Padding = new Padding(6, 1, 6, 1),
            FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand, AccessibleName = label.Replace("&", "")
        };
        b.Click += (_, _) => click();
        return b;
    }

    internal static FlowLayoutPanel Tools(string name) => new()
    {
        Name = name, Dock = DockStyle.Top, AutoSize = true, WrapContents = true,
        AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = Padding.Empty, Padding = new Padding(0, 0, 0, 5)
    };

    internal static ComboBox Choice(string name, int width, params string[] choices)
    {
        var c = new ComboBox
        {
            Name = name, AccessibleName = name, Width = width, DropDownStyle = ComboBoxStyle.DropDownList,
            FlatStyle = FlatStyle.Standard, Margin = new Padding(0, 4, 8, 4)
        };
        c.Items.AddRange(choices);
        if (choices.Length > 0) c.SelectedIndex = 0;
        return c;
    }

    internal static TextBox Entry(string name, string placeholder, int width) => new()
    {
        Name = name, AccessibleName = placeholder, PlaceholderText = placeholder, Width = width,
        Margin = new Padding(0, 4, 8, 4), BorderStyle = BorderStyle.FixedSingle
    };

    internal static Label Caption(string text) => new()
    {
        Text = text, AutoSize = true, Anchor = AnchorStyles.Left,
        Margin = new Padding(0,0,4,0), UseMnemonic = false
    };

    internal static void StyleTools(Control tools, ViewStyle p)
    {
        tools.BackColor = p.Background;
        foreach (Control control in tools.Controls)
        {
            if (control is Button b) p.StyleButton(b);
            else
            {
                control.ForeColor = p.Ink;
                control.BackColor = control is TextBox or ComboBox ? p.Surface : p.Background;
            }
        }
    }

    internal static string Age(double? ms) => ms switch
    {
        null => "—", < 1000 => $"{ms:N0} ms", < 60000 => $"{ms / 1000:N1} s",
        < 3600000 => $"{ms / 60000:N1} min", _ => $"{ms / 3600000:N1} h"
    };
    internal static string TextOr(string? text, string fallback = "Unknown") =>
        string.IsNullOrWhiteSpace(text) ? fallback : text;
    internal static string Local(DateTime utc) => utc.ToLocalTime().ToString("HH:mm:ss.fff");
    internal static bool Match(string value, string term) =>
        value.Contains(term, StringComparison.OrdinalIgnoreCase);
    internal static string Destination(Header? h) => h is null ? "—" : h.Destination?.ToString() ?? "Global";
    internal static int Px(this Control control, int pixels) => pixels * control.DeviceDpi / 96;
}

internal abstract class DiagnosticPage : UserControl
{
    protected readonly DiagnosticViews Host;
    protected ViewStyle Style => Host.Palette;
    protected AnalysisSnapshot Data => Host.Data;
    protected DiagnosticPage(DiagnosticViews host, string id)
    {
        Host = host;
        Name = id;
        Dock = DockStyle.Fill;
        Padding = new Padding(14, 10, 14, 10);
        AutoScaleMode = AutoScaleMode.Inherit;
    }
    internal abstract void Render();
    internal virtual Action CaptureNavigationState() => () => { };
    internal virtual void NewSession() {}
    internal virtual void Restyle() { BackColor = Style.Background; ForeColor = Style.Ink; }
}

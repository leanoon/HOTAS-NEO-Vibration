using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;

namespace NeoHaptics;

internal sealed class AboutWindow : Form
{
    public AboutWindow(UiText texts)
    {
        Text = texts.About;
        AutoScaleDimensions = new(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;

        var content = new FlowLayoutPanel
        {
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new(20, 16, 20, 16)
        };
        Controls.Add(content);
        string version = typeof(AboutWindow).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!
            .InformationalVersion;
        content.Controls.Add(new Label { AutoSize = true, Text = $"{texts.Title}  {version}", Margin = new(0, 0, 0, 10) });
        content.Controls.Add(new Label
        {
            AutoSize = true, Margin = new(0, 0, 0, 10),
            Text = texts.Choose("开源许可：MIT", "Open-source license: MIT")
        });
        AddLink("Github", "https://github.com/leanoon/HOTAS-NEO-Vibration");
        AddLink("BILIBILI 天涯摘星", "https://space.bilibili.com/20337");
        if (texts.Chinese)
        {
            AddLink("图马思特京东自营旗舰店", "https://mall.jd.com/index-1000097292.html");
        }

        var close = new Button { AutoSize = true, Text = texts.Choose("关闭", "Close"), DialogResult = DialogResult.OK, Margin = new(0, 8, 0, 0) };
        content.Controls.Add(close);
        AcceptButton = CancelButton = close;

        void AddLink(string label, string url)
        {
            var link = new LinkLabel { AutoSize = true, Text = label, Margin = new(0, 0, 0, 6) };
            link.LinkClicked += (_, _) =>
            {
                try
                {
                    using Process? browser = Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
                }
                catch (Win32Exception)
                {
                    MessageBox.Show(this, texts.Choose("无法打开链接。", "Could not open the link.") + "\n" + url,
                        Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            };
            content.Controls.Add(link);
        }
    }
}

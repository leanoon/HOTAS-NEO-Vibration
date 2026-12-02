using System.Globalization;

namespace NeoHaptics;

internal sealed class UiText(string mode)
{
    public string Mode { get; } = mode;
    public bool Chinese => Mode == "zh" || (Mode == "system" && CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "zh");

    public string Choose(string chinese, string english) => Chinese ? chinese : english;
    public string Title => Choose("HOTAS NEO 震动", "HOTAS NEO Haptics");
    public string OpenSettings => Choose("打开设置", "Open settings");
    public string Exit => Choose("退出并停止震动", "Exit and stop vibration");
    public string Language => Choose("语言", "Language");
    public string FollowSystem => Choose("跟随系统语言", "Use system language");
    public string Restore => Choose("恢复默认", "Reset defaults");
    public string About => Choose("关于", "About");
    public string TestVibration => Choose("震动测试", "Preview");
    public string TestStrength => Choose("试震强度", "Test strength");
    public string TestHint(bool enabled) => enabled
        ? Choose("调节时试震约 0.7 秒。试震强度不会保存。", "Adjust for a 0.7 s pulse. Test values are temporary.")
        : Choose("勾选后可用滑杆测试实际力度。", "Enable to try the vibration strength.");
    public string Saved => Choose("已保存到 settings.json", "Saved to settings.json");
    public string Restored => Choose("已恢复默认震动参数", "Default tuning restored");
    public string RestoreError => Choose("无法恢复默认，请检查配置文件", "Could not restore defaults. Check the configuration file.");
    public string SaveError => Choose("配置尚未保存，修复 settings.json 后会重试", "Changes pending. Fix settings.json to retry.");
    public string ReadError => Choose("无法读取 settings.json，仍使用上一份有效配置", "Using the last valid settings.json.");
    public string Saving => Choose("正在保存…", "Saving…");
    public string Loaded => Choose("已载入 settings.json", "Loaded settings.json");
    public string Hint => Choose("改动自动保存 · 0% 关闭该项", "Changes save automatically. 0% turns an effect off.");
    public string Discard => Choose("还有未保存的改动。仍然退出？", "Unsaved changes remain. Exit anyway?");
    public string Duplicate => Choose("HOTAS NEO 已在运行。请先退出旧版本，或从托盘打开现有设置。",
        "HOTAS NEO is already running. Quit the old version or open the existing settings from the tray.");
    public string StartupError => Choose("启动失败。请检查配置或查看日志。", "Could not start. Check the settings or log.");

    public string StrengthLabel(Strength value) => value switch
    {
        Strength.Global => Choose("总强度上限", "Master limit"),
        Strength.GearWind => Choose("起落架破风", "Gear wind"),
        Strength.Touchdown => Choose("起落架触地", "Touchdown"),
        Strength.FlapWind => Choose("襟翼破风", "Flap wind"),
        Strength.GroundRoll => Choose("地面滑跑", "Ground roll"),
        Strength.Stall => Choose("失速抖动", "Stall buffet"),
        _ => throw new ArgumentOutOfRangeException(nameof(value))
    };

    public string Describe(TrayStatus status)
    {
        if (status.Failure is not null)
        {
            return Choose("震动已停止 · 请查看日志", "Vibration stopped. See the log.");
        }
        string sim = status.Testing ? Choose("震动测试", "Vibration test") : status.FlightActive ? Choose("飞行数据正常", "Flight active")
            : status.SimConnected ? Choose("等待飞行", "Waiting for flight") : Choose("等待 MSFS", "Waiting for MSFS");
        string neo = status.DeviceReady ? Choose("NEO 已就绪", "NEO ready")
            : status.DeviceOpen ? Choose("NEO 正在初始化", "NEO starting") : Choose("等待 NEO", "Waiting for NEO");
        return $"{sim} · {neo} · {Choose("输出", "Output")} {status.OutputPercent}%";
    }
}

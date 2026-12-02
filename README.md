# HOTAS NEO 震动 · MSFS 2024

[English](README.en.md)

HOTAS-NEO-Vibration 是一款 Windows 托盘程序，为 Microsoft Flight Simulator 2024 中的图马思特 T.Flight HOTAS NEO 增加起落架破风、机轮触地、襟翼破风、地面滑跑和失速抖动。程序直接使用图马思特官方 PC 驱动，玩家无需安装《皇牌空战 8》。

## 使用条件

- Windows x64 和 Microsoft Flight Simulator 2024。便携包内置 .NET 10 桌面运行时。
- T.Flight HOTAS NEO，已实机验证。T.Flight HOTAS NEO X 预计可在 PC 上的 NEO 模式下工作，仍待实机验证。请安装对应的官方 PC 驱动。[NEO 驱动](https://support.thrustmaster.com/zh/product/t-flight-hotas-neo-zh/) · [NEO X 驱动](https://support.thrustmaster.com/zh/product/t-flight-hotas-neo-x-zh/)
- 64 位 SimConnect。带 SimConnect 的便携包优先验证并使用包内的 DLL，即使电脑上已经装了 SDK。内置文件缺失或校验失败时，软件会查找本机的兼容版本。[MSFS 2024 SDK 下载说明](https://docs.flightsimulator.com/msfs2024/flighting/msfs-2024-sdk-introduction/)

## 解压、试用和安装

1. 从 [GitHub Releases](https://github.com/leanoon/HOTAS-NEO-Vibration/releases/latest) 下载 Windows x64 便携 ZIP，完整解压到自己选的目录。建议使用仅含 ASCII 字符的路径，例如 `D:\Games\HOTAS-NEO`。
2. 双击外层的 `Start-NEO.cmd` 即可手动试用。外层已带有预设的 `settings.json`。启动时会验证图马思特驱动并查找 SimConnect，如有必要会提示选择文件。
3. 要随模拟器启动，双击 `Install-NEO.cmd`。脚本只注册本程序的 MSFS 2024 启动项，模拟器下次启动时生效。若找不到 MSFS 配置，请先启动并退出模拟器一次。
4. 双击 `Uninstall-NEO.cmd` 可解除自动启动注册。程序文件和调校可留作手动使用。若更换安装目录，先把旧的 `settings.json` 复制到新目录外层，再从新位置运行安装脚本。

程序和 DLL 位于 `App` 子目录。托盘图标可打开设置或选择「退出并停止震动」。程序可以提前启动，等模拟器提供飞行数据。模拟器退出后，程序会清零震动并自动退出。

## 震动预览和调校

托盘设置支持中文、English 和跟随系统语言。勾选「震动测试」后，试震滑杆会按所选百分比短震约 0.7 秒。飞行效果暂停，五项效果设置锁定。取消勾选或关闭设置窗口即可结束试震。

托盘中的强度改动自动保存到外层的 `settings.json`，也可以直接编辑该文件。每项持续强度上限可设为 0–100%，设为 0 会关闭该项。「恢复默认」会恢复以下参数，并保留语言和 SimConnect 路径。

| 效果 | 配置项 | 默认上限 |
| --- | --- | ---: |
| 起落架破风 | `gearWind` | 22% |
| 机轮触地 | `touchdown` | 100% |
| 襟翼破风 | `flapWind` | 18% |
| 地面滑跑 | `groundRoll` | 40% |
| 失速抖动 | `stall` | 70% |

总强度上限默认为 100%。起落架和襟翼破风会相加。触地和失速优先，触发时减弱背景震动。主轮和中间轮的触地脉冲分别输出，强度根据下沉速度和接地时整机 G 值变化估算。滑跑震动随地速增强，默认 2 节开始、40 节达到上限。

`gearWind.impactPercent` 默认是 80%，用于起落架放出和收妥时的短冲击。放出时，100 毫秒峰值结束后默认直接降到 16%，再用 500 毫秒过渡到实时破风。可用 `gearWind.extensionFallMilliseconds` 调整从峰值降到 16% 的耗时。收妥时，100 毫秒峰值结束后立即停止起落架冲击。单独放襟翼达到 18% 或更低的设定上限时，可触发一次 27%、200 毫秒的助振。短冲击和助振受总上限约束。

## 从源码构建

需要 .NET 10 SDK x64。复制 [`settings.example.json`](settings.example.json) 为 `settings.json`，填写本机 SimConnect DLL 的绝对路径，再运行 [`Build-NEO.cmd`](Build-NEO.cmd)。使用 `Start-NEO.cmd` 启动，或运行下面的命令做软件自检。

```powershell
dotnet .\publish-tray-v2\NeoHaptics.dll --self-test --config .\settings.json
```

运行 [`Build-Package.ps1`](Build-Package.ps1) 可在 `artifacts` 生成标准 Windows x64 便携 ZIP。打包时传入 `-SimConnectDllPath` 并指定已验证的微软 SDK 原生 DLL，可生成单独的 `-portable-simconnect.zip`，其中附有 [SimConnect 第三方声明](SimConnect-NOTICE.txt)。程序会验证驱动核心库与 SimConnect 的 SHA-256。日志位于配置旁的 `logs` 目录。

源码目录的 `Test-NEO.cmd` 可测试两次短震。若只需观察飞行数据，可用上面的自检命令格式，将 `--self-test` 换成 `--monitor --seconds 30`。图马思特 SDK 可能触发 Windows 防火墙提示，本机使用可以取消提示。

项目源码采用 [MIT 许可](LICENSE)。压缩包中随附的 .NET 运行时许可位于 `App/Third-Party`。

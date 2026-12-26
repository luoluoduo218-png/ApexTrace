# ApexTrace

**Le Mans Ultimate 遥测分析与 3D 双车回放** · [English](README.md)

[下载 v0.8.0 · Windows x64](https://github.com/luoluoduo218-png/ApexTrace/releases/download/v0.8.0/ApexTrace-v0.8.0-win-x64.zip)　·　[更新说明与校验值](https://github.com/luoluoduo218-png/ApexTrace/releases/tag/v0.8.0)　·　[下载源码](https://github.com/luoluoduo218-png/ApexTrace/releases/download/v0.8.0/ApexTrace-v0.8.0-source.zip)

把两个实跑圈放在同一条赛道上，找出时间差从哪里开始拉大。选中一个弯组，车速、油门、制动和转向曲线随回放同步定位。程序只读访问 LMU，数据保存在本机。

![斯帕双车追逐，可同时查看两车的速度、挡位和踏板](docs/images/3d-comparison.png)

**蓝车是当前圈，橙车是参考圈。** 选择「同位置」核对同一距离上的走线和操作，切换到「同时间」观察追逐过程。两辆车可以相互穿过。左键旋转、右键平移、滚轮缩放。点击画面后按 F 跟随蓝车，按 R 跟随橙车，双击恢复自动取景。[查看回放操作](docs/product-spec/REPLAY_AND_CAPTURE.md)

## 第一次记录

1. 解压 Windows 版 ZIP，运行 `ApexTrace.exe`。程序自带运行环境，无需安装 .NET。当前版本尚未签名，Windows 可能提示核对发布者。
2. 在设置里确认 LMU 安装目录。在游戏中启用 Plugins，进入可以驾驶的赛道。
3. 切到「实时采集」，点击「开始记录」。完成几圈后结束记录，确认保存到记录库。
4. 进入「双圈对比」，选择两个计时圈。游戏关闭后也能打开已保存的 `.apextrace`，或导入 LMU 在 `UserData\Telemetry` 下生成的受支持 DuckDB 文件。

## 从圈差找到具体动作

以图中的斯帕为例，L16 比 L7 慢 **0.952 秒**。第二赛段反而更快，第三赛段慢了 **0.856 秒**。选择最后一个弯组，逐段看入弯、弯中和出弯的差值。正值表示当前圈慢，负值表示当前圈快。

![逐弯对比、分段时间与遥测曲线](docs/images/lap-comparison.png)

打开「驾驶教练」，把想练的弯组设为半速循环。先看两圈的补油位置差了多少米，再看车速和出口时间。个人目标线会标明实跑与组合估算的区别。[查看练习方法](docs/product-spec/DRIVING_COACH.md)

![中文版驾驶教练，显示补油位置、车速和操作曲线](docs/images/chinese-localization.png)

## 赛道随实跑记录逐步补全

正常驾驶并保存记录。程序利用位置和道路横向数据重建道路，匹配到相同布局的新场次后，可以补充已观测路面。剖面图显示高程、纵坡、横坡和覆盖率。缺少实测的部分会保留估算或缺失标记。还可以导入有使用权的 CSV 边界或 OBJ 路面。[赛道库与导入说明](docs/releases/v0.4.0.md)

| 戴通纳单圈回放 | 路面横坡与高程 |
| --- | --- |
| [![同步仪表和事件时间线](docs/images/lap-replay.png)](docs/images/lap-replay.png) | [![戴通纳倾斜弯道的赛道剖面](docs/images/road-profile.png)](docs/images/road-profile.png) |

## 区分进站、驾驶变化与调校效果

- **进站分段**会区分正常进站、返回车库和记录中断。在数据连续时，显示维修区耗时、停车时间和加油量。仅凭回库动作无法确认具体修改了哪些设置。
- **本场诊断**列出可比圈和筛除原因。在「可调项」中确认实际能调整的部件和方向。试调轮胎压力还要填写可靠的热压目标。证据不足时先显示观察结果。
- **A/B 验证**先用至少三个可比圈锁定 A，再从同车、同布局的另一场记录选取至少三个可比圈作为 B。每次只改一项，尽量保持相同起始油量、胎龄和环境条件。退出程序会释放 A 组。[查看调校验证流程](docs/product-spec/SETUP_GARAGE.md)

| 多圈总览 | 可比圈筛选 |
| --- | --- |
| [![有效圈、进出站和残圈](docs/images/multi-lap-overview.png)](docs/images/multi-lap-overview.png) | [![七个有效圈中只有两个满足可比条件，暂缓调整](docs/images/setup-advice.png)](docs/images/setup-advice.png) |

## 本地数据与开发

已保存场次位于 `%LOCALAPPDATA%\ApexTrace\Sessions`，恢复记录位于 `%LOCALAPPDATA%\ApexTrace\Temp`。程序不写入游戏内存，不自动改车，也不解密受保护的游戏资源。公开反馈前请检查附件中的个人信息。

在 Windows x64 上使用 PowerShell 7。脚本会按需安装指定版本的 .NET 10 SDK 到项目目录。

```powershell
git clone https://github.com/luoluoduo218-png/ApexTrace.git
cd ApexTrace
.\scripts\test.ps1
.\scripts\publish.ps1 -VerifyUI
```

输出位于项目根目录的 `ApexTrace-完整版\ApexTrace.exe` 和 `ApexTrace-完整版.zip`。开发时也可直接运行 [ApexTrace-预览.cmd](ApexTrace-预览.cmd)。

[测试说明](docs/VERIFICATION.md) · [语言包](docs/LANGUAGE_PACKS.md) · [MIT 许可](LICENSE) · [第三方声明](THIRD_PARTY_NOTICES.md)

ApexTrace 是独立的社区项目，与 Studio 397、Motorsport Games、FIA 世界耐力锦标赛和 Le Mans Ultimate 无隶属关系。商标归各自权利人所有。

# 公开源码部分

这里放的是残留清理者的**清理引擎**与**命令行示例**，官方桌面版的界面、账号、评价和授权模块不在这里。

## 目录

| 路径 | 内容 |
| --- | --- |
| `ResidualCleaner.Core/` | 引擎：清单、扫描、清理、隔离、报告、防复活、规则库、更新检查 |
| `ResidualCleaner.Cli/` | 命令行示例（`rc`），可直接跑扫描与清理，也可当作引擎的调用样例 |
| `../rules/apps.json` | 在线规则包，客户端每 12 小时拉一次 |

## 公开 / 不公开

| 模块 | 状态 | 原因 |
| --- | --- | --- |
| 应用清单、扫描、清理、注册表、服务、计划任务 | 公开 | 通用能力，也是这个工具能被信任的基础 |
| 隔离区、快照对比报告、防复活监控 | 公开 | 安全机制应该可以被任何人审阅 |
| 规则库、在线更新、版本检查 | 公开 | 规则本来就以 JSON 形式对所有人开放 |
| 桌面界面与交互（Avalonia） | 不公开 | 品牌与产品形态 |
| 登录注册、本机账号、匿名编号 | 不公开 | 涉及用户数据 |
| 评价专区、点赞回复、管理员置顶 | 不公开 | 涉及用户数据与云端接口 |
| 授权与激活码校验 | 不公开 | 商业化部分 |
| 云端接口地址、令牌、表结构 | 不公开 | 安全 |

公开不代表放弃著作权，具体许可见仓库根目录 `LICENSE`：可读、可学、可自建自用，**不可商用、不可改个名字再发**。

## 构建

需要 .NET 8 SDK（Windows）。

```powershell
cd src
dotnet build -c Release
```

产物：

- `ResidualCleaner.Core/bin/Release/net8.0-windows/ResidualCleaner.Core.dll`
- `ResidualCleaner.Cli/bin/Release/net8.0-windows/rc.exe`

## 命令行

```
rc scan [--brand=360|2345|tn|ks] [--size]   扫描本机存在的目标软件及其残留
rc entries                                  列出注册表里的相关卸载项
rc clean --app=<key> [--yes]                清理某个软件的残留（默认只预览）
rc q [--restore=<id>] [--purge]             隔离区：列出 / 还原 / 清理过期
rc rules [--update]                         规则库：查看版本 / 立即更新
```

实际输出（本机，1.3.12）：

```
> rc scan --brand=tn --size
软件                      品牌    条目  占用
QQ                        tn      3     -
微信                      tn      2     1.7 GB
命中 2 款，合计 1.7 GB

> rc clean --app=wechat
微信 残留 2 项，合计 1.7 GB
  目录    C:\Users\...\AppData\Roaming\Tencent\xwechat      1.6 GB
  目录    C:\Users\...\Documents\xwechat_files              128.4 MB  含用户数据
其中 1 项位于用户数据目录（聊天记录、文档等），默认不清理。
```

`clean` 默认只预览，加 `--yes` 才动手；落在 `Documents`、`WeChat Files`、`QQ\Users` 这类用户数据目录里的项，即使加了 `--yes` 也会跳过，要连聊天记录一起删必须显式加 `--allow-user-data`。

## 用引擎写自己的工具

```csharp
using ResidualCleaner.Core.Data;
using ResidualCleaner.Core.Models;
using ResidualCleaner.Core.Services;

var apps = AppCatalog.Apps();
RuleLibrary.LoadLocal();
RuleLibrary.Apply(apps);

var app = apps.First(a => a.Key == "360safe");
var before = new Scanner().ScanApp(app, withSize: true);
var engine = new CleanerEngine(Console.WriteLine, quarantine: true);
var result = engine.CleanItems(before);
var after = new Scanner().ScanApp(app, withSize: true);
var report = ReportService.Build(new[] { app }, before, after, result);
Console.WriteLine($"{result.Ok} 成功 / {result.Fail} 失败，报告：{report.Html}");
```

`CleanerEngine` 的第四个参数 `quarantine` 默认开，删掉的文件会进 `%LOCALAPPDATA%\ResidualCleaner\quarantine`，7 天内可用 `QuarantineService.Restore` 还原 —— 自己封装时别为了省事关掉它。

## 边界

- 只处理清单内的国产品牌全家桶（360 / 2345 / 腾讯 / 金山），不是通用卸载器。
- 需要管理员权限才能读 `HKLM`、删 `Program Files`；只读扫描可普通权限运行。
- 规则文件是纯数据，改错会误删，改动前先看 `rules/apps.json` 的 `key` 是否对应清单。
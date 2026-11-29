using System.Collections.ObjectModel;
using System.IO;
using Microsoft.Maui.Controls;
using Microsoft.Maui.Dispatching;
using Microsoft.Maui.Graphics;
using ResidualCleaner.Maui.Data;
using ResidualCleaner.Maui.Models;
using ResidualCleaner.Maui.Services;
using ResidualCleaner.Maui.ViewModels;

namespace ResidualCleaner.Maui;

public partial class MainPage : ContentPage
{
    private readonly ObservableCollection<AppRowViewModel> _rows360 = new();
    private readonly ObservableCollection<AppRowViewModel> _rows2345 = new();
    private readonly List<AppRowViewModel> _allRows = new();
    private readonly ObservableCollection<ResidualRowViewModel> _residualRows = new();
    private readonly Dictionary<string, List<CleanItem>> _itemsByApp = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<CleanItem> _commonItems = new();
    private readonly AppLogger _logger = new();
    private bool _bootSyncing;
    private bool _scanned;
    private IDispatcherTimer? _rebootTimer;
    private int _rebootLeft;

    public MainPage()
    {
        InitializeComponent();
        AppList360.ItemsSource = _rows360;
        AppList2345.ItemsSource = _rows2345;
        ResidualList.ItemsSource = _residualRows;

        _logger.OnLog += AppendLog;
        _logger.Log("残留清理卫士已启动，正在请求管理员权限…");

        VersionText.Text = $"v{AppPaths.AppVersion}";
        AboutVersion.Text = $"版本 {AppPaths.AppVersion}";
        AboutLogDir.Text = $"日志目录：{AppPaths.LogDir}";
        FooterLog.Text = $"日志：{AppPaths.LogFile}";

        RefreshBootState();
        ApplyNavState(NavHome, true);
        AdminBadge.IsVisible = Elevation.IsAdmin();
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (_scanned) return;
        _scanned = true;
        await SafeRun(StartScanAsync, "扫描");
    }

    private static Color C(string key) => (Color)Application.Current!.Resources[key];

    private void ApplyNavState(Button btn, bool active)
    {
        btn.BackgroundColor = active ? C("AppCardColor") : C("AppBackgroundColor");
        btn.TextColor = active ? C("AppAccentColor") : C("AppTextSubColor");
    }

    private void SwitchPanel(string tag)
    {
        HomePanel.IsVisible = tag == "Home";
        Panel360.IsVisible = tag == "360";
        Panel2345.IsVisible = tag == "2345";
        SettingsPanel.IsVisible = tag == "Settings";
        ApplyNavState(NavHome, tag == "Home");
        ApplyNavState(Nav360, tag == "360");
        ApplyNavState(Nav2345, tag == "2345");
        ApplyNavState(NavSettings, tag == "Settings");
    }

    private void OnNavClick(object? sender, EventArgs e)
    {
        var tag = (sender as Button)?.CommandParameter?.ToString() ?? "Home";
        SwitchPanel(tag);
    }

    private void OnEnterGroup(object? sender, EventArgs e)
    {
        var tag = (sender as Button)?.CommandParameter?.ToString() ?? "360";
        SwitchPanel(tag);
    }

    private void ShowLoading(string text)
    {
        LoadingText.Text = text;
        LoadingIndicator.IsRunning = true;
        LoadingOverlay.IsVisible = true;
    }

    private void HideLoading()
    {
        LoadingOverlay.IsVisible = false;
        LoadingIndicator.IsRunning = false;
    }

    private async Task SafeRun(Func<Task> action, string label)
    {
        try { await action(); }
        catch (Exception ex)
        {
            AppendLog($"{label}异常：{ex.Message}");
            StatusText.Text = $"{label}失败：{ex.Message}";
            TechState.Text = $"{label}失败";
        }
        finally { HideLoading(); }
    }

    private void RefreshBootState()
    {
        _bootSyncing = true;
        var enabled = BootGuard.IsEnabled();
        BootRegister.IsChecked = enabled;
        BootStateText.Text = enabled ? "已开启：下次登录自动弹出巡检小窗" : "未开启（计划任务优先，失败退回注册表启动项）";
        BootCardTitle.Text = BootGuard.StateText();
        _bootSyncing = false;
    }

    private void OnBootToggle(object? sender, CheckedChangedEventArgs e)
    {
        if (_bootSyncing) return;
        try
        {
            var enable = BootRegister.IsChecked;
            var (ok, detail) = BootGuard.SyncState(enable);
            BootStateText.Text = detail;
            BootCardTitle.Text = BootGuard.StateText();
            if (!ok)
            {
                _bootSyncing = true;
                BootRegister.IsChecked = BootGuard.IsEnabled();
                _bootSyncing = false;
            }
        }
        catch (Exception ex)
        {
            BootStateText.Text = "设置失败：" + ex.Message;
        }
    }

    private void OnPatrolClick(object? sender, EventArgs e) => _ = SafeRun(StartResidualAsync, "巡检");
    private void OnRescanClick(object? sender, EventArgs e) => _ = SafeRun(StartScanAsync, "扫描");

    private async Task StartScanAsync()
    {
        ShowLoading("正在扫描本机…");
        var worker = new WorkerService();
        Wire(worker);
        TechBadgeText.Text = "运行中";
        TechState.Text = "正在扫描本机…";
        StatusText.Text = "正在扫描本机…";
        var result = await worker.RunAsync(WorkerMode.Scan);
        OnScanCompleted(result);
    }

    private async Task StartResidualAsync()
    {
        ShowLoading("正在巡检本机残留…");
        var worker = new WorkerService();
        Wire(worker);
        TechBadgeText.Text = "运行中";
        StatusText.Text = "正在巡检本机残留…";
        var result = await worker.RunAsync(WorkerMode.Residual, new WorkerPayload { Deep = true });
        StatusText.Text = result.Items == null ? "巡检失败：" + result.Error : $"巡检完成：{result.Items.Count} 个残留项。";
        RenderSolutions(result);
    }

    private void Wire(WorkerService worker)
    {
        worker.OnLog += msg => Dispatcher.Dispatch(() => AppendLog(msg));
        worker.OnProgress += (_, msg) => Dispatcher.Dispatch(() =>
        {
            TechState.Text = msg;
            StatusText.Text = msg;
        });
    }

    private void OnScanCompleted(WorkerResult result)
    {
        if (!string.IsNullOrEmpty(result.Error))
        {
            TechState.Text = "扫描失败";
            StatusText.Text = "扫描失败：" + result.Error;
            return;
        }

        _allRows.Clear();
        _rows360.Clear();
        _rows2345.Clear();
        _itemsByApp.Clear();
        _commonItems.Clear();

        if (result.Items != null)
        {
            foreach (var item in result.Items)
            {
                if (string.IsNullOrEmpty(item.AppKey))
                {
                    _commonItems.Add(item);
                }
                else if (!_itemsByApp.TryGetValue(item.AppKey, out var list))
                {
                    _itemsByApp[item.AppKey] = new List<CleanItem> { item };
                }
                else
                {
                    list.Add(item);
                }
            }
        }

        var running = 0;
        if (result.Status != null)
        {
            foreach (var (key, status) in result.Status)
            {
                if (status == null || !status.Installed) continue;
                var app = AppCatalog.Apps().FirstOrDefault(a => a.Key == key);
                if (app == null) continue;
                _itemsByApp.TryGetValue(key, out var items);
                var row = new AppRowViewModel(app)
                {
                    Note = status.Note,
                    Detail = BuildDetail(items ?? new List<CleanItem>()),
                };
                if (row.Running) running++;
                _allRows.Add(row);
                if (AppCatalog.Is2345(app.Key)) _rows2345.Add(row); else _rows360.Add(row);
            }
        }

        long size = 0;
        if (result.Summary != null && result.Summary.TryGetValue("size", out var s) && s is long l) size = l;

        HomeAppCount.Text = _allRows.Count.ToString();
        HomeRunCount.Text = running.ToString();
        HomeItemCount.Text = (result.Items?.Count ?? 0).ToString();
        HomeSize.Text = AppPaths.HumanSize(size);

        DetectCount360.Text = $"检测到 {_rows360.Count} 款";
        DetectCount2345.Text = $"检测到 {_rows2345.Count} 款";
        CleanStats360.Text = $"{_rows360.Count} 款";
        CleanStats2345.Text = $"{_rows2345.Count} 款";
        TechState.Text = "演示状态：等待开始";
        StatusText.Text = $"扫描完成：{_allRows.Count} 款已安装，{result.Items?.Count ?? 0} 个可清理项。";
        UpdateSelectedCount();
        RenderSolutions(result);
        _ = LoadAppIconsAsync();
    }

    private async Task LoadAppIconsAsync()
    {
        var rows = _allRows.ToList();
        foreach (var row in rows)
        {
            var items = _itemsByApp.TryGetValue(row.App.Key, out var list) ? list : null;
            var source = await Task.Run(() => IconService.Resolve(row.App, items));
            Dispatcher.Dispatch(() => row.IconSource = source);
        }
    }

    private async Task LoadResidualIconsAsync()
    {
        var rows = _residualRows.ToList();
        foreach (var row in rows)
        {
            var source = await Task.Run(() => IconService.Resolve(row.Item));
            Dispatcher.Dispatch(() => row.IconSource = source);
        }
    }

    private static string BuildDetail(List<CleanItem> items)
    {
        var parts = items.Take(4).Select(i => $"{i.KindLabel} · {Shorten(i.Target)}");
        return string.Join("  ", parts);
    }

    private static string Shorten(string text) => text.Length <= 44 ? text : text[..41] + "…";

    private ObservableCollection<AppRowViewModel> GroupRows(string group) =>
        group == "2345" ? _rows2345 : _rows360;

    private void OnSelectAll(object? sender, EventArgs e)
    {
        var group = (sender as Button)?.CommandParameter?.ToString() ?? "360";
        foreach (var row in GroupRows(group)) row.IsChecked = true;
        UpdateSelectedCount();
    }

    private void OnClearAll(object? sender, EventArgs e)
    {
        var group = (sender as Button)?.CommandParameter?.ToString() ?? "360";
        foreach (var row in GroupRows(group)) row.IsChecked = false;
        UpdateSelectedCount();
    }

    private List<AppRowViewModel> SelectedRows(string group) => GroupRows(group).Where(r => r.IsChecked).ToList();

    private void UpdateSelectedCount()
    {
        ActionButton360.Text = $"卸载选中（{SelectedRows("360").Count}）";
        ActionButton2345.Text = $"卸载选中（{SelectedRows("2345").Count}）";
    }

    private void OnActionClick(object? sender, EventArgs e)
    {
        var group = (sender as Button)?.CommandParameter?.ToString() ?? "360";
        _ = SafeRun(async () =>
        {
            var selected = SelectedRows(group);
            if (selected.Count == 0)
            {
                StatusText.Text = "请先勾选要清理的产品。";
                return;
            }
            await RunUninstall(selected.Select(r => r.App).ToList());
        }, "卸载");
    }

    private async Task RunUninstall(List<AppDefinition> selected)
    {
        ActionButton360.IsEnabled = false;
        ActionButton2345.IsEnabled = false;
        ShowLoading("正在拆解清理勾选项…");
        TechBadgeText.Text = "运行中";
        StatusText.Text = "正在处理勾选项…";

        try
        {
            var payload = new WorkerPayload
            {
                Apps = selected,
                ItemsByApp = _itemsByApp,
                ExtraItems = _commonItems,
                Deep = false,
            };

            var worker = new WorkerService();
            Wire(worker);
            var result = await worker.RunAsync(WorkerMode.Uninstall, payload);

            ShowResidual(result.Engine);
            var didWork = string.IsNullOrEmpty(result.Error) && result.Engine != null && (result.Engine.Ok > 0 || result.Engine.Pending > 0);
            if (didWork) ShowRebootPrompt();
        }
        finally
        {
            ActionButton360.IsEnabled = true;
            ActionButton2345.IsEnabled = true;
            TechBadgeText.Text = "待命";
        }
    }

    private void ShowResidual(EngineResult? engine)
    {
        _residualRows.Clear();
        if (engine == null) return;
        foreach (var row in engine.Rows)
        {
            var item = new CleanItem
            {
                Kind = row.Kind,
                Target = row.Target,
                Label = row.Label,
                AppName = row.KindLabel,
                Size = row.Size,
            };
            _residualRows.Add(new ResidualRowViewModel(item)
            {
                Status = row.Ok ? row.Detail : "✘ " + row.Detail,
            });
        }
        RefreshResidualSummary();
        ResidualOverlay.IsVisible = _residualRows.Count > 0;
        _ = LoadResidualIconsAsync();
    }

    private void RefreshResidualSummary()
    {
        var size = _residualRows.Sum(r => r.Item.Size);
        ResidualSummary.Text = $"共 {_residualRows.Count} 项，占用 {AppPaths.HumanSize(size)}。";
    }

    private void OnResidualClose(object? sender, EventArgs e) => ResidualOverlay.IsVisible = false;

    private void OnResidualScan(object? sender, EventArgs e) => _ = SafeRun(async () =>
    {
        try
        {
            ResidualScan.IsEnabled = false;
            ShowLoading("正在深度扫描残留…");
            ResidualStatus.Text = "深度扫描残留文件…";
            var worker = new WorkerService();
            Wire(worker);
            await worker.RunAsync(WorkerMode.Residual, new WorkerPayload { Deep = true });
        }
        finally { ResidualScan.IsEnabled = true; HideLoading(); }
    }, "深度扫描");

    private void OnResidualClean(object? sender, EventArgs e) => _ = SafeRun(async () =>
    {
        try
        {
            var items = _residualRows.Where(r => r.IsChecked).Select(r => r.Item).ToList();
            if (items.Count == 0) { ResidualStatus.Text = "没有勾选项目。"; return; }
            ResidualClean.IsEnabled = false;
            ShowLoading("正在删除勾选项目…");
            ResidualStatus.Text = $"正在删除 {items.Count} 个项目…";
            var worker = new WorkerService();
            Wire(worker);
            var result = await worker.RunAsync(WorkerMode.Clean, new WorkerPayload { Items = items });
            ApplyResidualResult(result);
        }
        finally { ResidualClean.IsEnabled = true; HideLoading(); }
    }, "删除");

    private void ApplyResidualResult(WorkerResult result)
    {
        if (!string.IsNullOrEmpty(result.Error))
        {
            ResidualStatus.Text = "任务失败：" + result.Error;
            return;
        }

        if (result.Items != null)
        {
            _residualRows.Clear();
            foreach (var item in result.Items) _residualRows.Add(new ResidualRowViewModel(item));
        }

        if (result.Engine != null)
        {
            foreach (var row in result.Engine.Rows)
            {
                var match = _residualRows.FirstOrDefault(r => r.Item.Target == row.Target);
                if (match != null)
                {
                    match.Item.Size = row.Size;
                    match.Status = row.Ok ? row.Detail : "✘ " + row.Detail;
                }
            }
        }
        RefreshResidualSummary();
        ResidualStatus.Text = "清理完成。";
        _ = LoadResidualIconsAsync();
    }

    private void ShowRebootPrompt()
    {
        RebootBar.IsVisible = true;
        RebootYes.IsVisible = true;
        RebootUndo.IsVisible = false;
        RebootTitle.Text = "清理完成，是否重启以完成残留清理？";
        RebootHint.Text = "安排后 20 秒内可撤销，重启前可随时取消。";
    }

    private void OnRebootYes(object? sender, EventArgs e)
    {
        try
        {
            var (ok, detail) = SystemActions.ScheduleReboot(20);
            if (!ok)
            {
                RebootHint.Text = "重启安排失败：" + detail;
                return;
            }
            _rebootLeft = 20;
            RebootYes.IsVisible = false;
            RebootUndo.IsVisible = true;
            RebootTitle.Text = "已安排 20 秒后重启";
            RebootHint.Text = $"剩余 {_rebootLeft} 秒，点击撤销可取消。";

            _rebootTimer = Dispatcher.CreateTimer();
            _rebootTimer.Interval = TimeSpan.FromSeconds(1);
            _rebootTimer.Tick += (_, _) =>
            {
                _rebootLeft--;
                if (_rebootLeft <= 0) { HideRebootBar(); return; }
                RebootHint.Text = $"剩余 {_rebootLeft} 秒，点击撤销可取消。";
            };
            _rebootTimer.Start();
        }
        catch (Exception ex)
        {
            RebootHint.Text = "重启安排失败：" + ex.Message;
        }
    }

    private void OnRebootUndo(object? sender, EventArgs e)
    {
        try { SystemActions.CancelReboot(); } catch { }
        HideRebootBar();
        StatusText.Text = "已取消重启安排。";
    }

    private void HideRebootBar()
    {
        _rebootTimer?.Stop();
        _rebootTimer = null;
        RebootBar.IsVisible = false;
    }

    private void RenderSolutions(WorkerResult result)
    {
        var solutions = result.Engine != null ? Solutions.Collect(result.Engine.Rows) : new List<Solution>();
        SolBullets.Clear();
        if (solutions.Count == 0)
        {
            SolTitle.Text = "被内核驱动拦截";
            SolTitle.TextColor = C("AppDangerColor");
            AddBullet("先退出对应软件托盘并关闭自我保护，再执行清理");
            AddBullet("已有残留驱动就进安全模式清理，正常模式下删不掉是预期行为");
            return;
        }

        var first = solutions[0];
        SolTitle.Text = first.Title;
        SolTitle.TextColor = first.Level == "danger" ? C("AppDangerColor") : C("AppAccentColor");
        foreach (var step in first.Steps) AddBullet(step);
    }

    private void AddBullet(string text)
    {
        SolBullets.Add(new Label
        {
            Text = "· " + text,
            FontSize = 10,
            TextColor = C("AppTextSubColor"),
            LineBreakMode = LineBreakMode.WordWrap,
        });
    }

    private async void OnCheckUpdateClick(object? sender, EventArgs e) => await CheckUpdateAsync();

    public async Task CheckUpdateAsync()
    {
        UpdateButton.IsEnabled = false;
        UpdateTrack.IsVisible = true;
        UpdateProgress.IsVisible = true;
        UpdateProgress.Text = "正在检查版本…";
        var lastBytes = 0L;
        var lastStamp = DateTime.UtcNow;
        try
        {
            var release = await Updater.FetchLatestAsync();
            var hasUpdate = Updater.IsNewer(release.Tag);
            if (!hasUpdate)
            {
                UpdateStatus.Text = $"当前已是最新（{AppPaths.AppVersion}）";
                HideUpdateProgress();
                return;
            }

            var asset = Updater.PickZipAsset(release) ?? Updater.PickExeAsset(release);
            if (asset == null)
            {
                UpdateStatus.Text = $"发现新版本 {release.Tag}，但未找到可安装包，请手动到 Releases 下载";
                HideUpdateProgress();
                return;
            }

            var isZip = asset.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);
            UpdateStatus.Text = $"发现新版本 {release.Tag}，正在测速选择链路…";
            var urls = Updater.BuildMirrorUrls(asset.Url);
            var url = await Updater.PickFastestAsync(urls, AppendLog);
            var dest = Path.Combine(AppPaths.UpdateDir, isZip ? "ResidualCleaner-update.zip" : "ResidualCleaner-update.exe");
            UpdateProgress.Text = "开始下载…";
            await Updater.DownloadAsync(url, dest, (done, total) =>
            {
                Dispatcher.Dispatch(() =>
                {
                    var pct = total > 0 ? done * 100.0 / total : 0;
                    UpdateFill.WidthRequest = 272 * pct / 100.0;
                    var now = DateTime.UtcNow;
                    var secs = (now - lastStamp).TotalSeconds;
                    var speed = secs > 0.5 ? (done - lastBytes) / secs : 0;
                    lastBytes = done;
                    lastStamp = now;
                    var sizeText = total > 0 ? $"{AppPaths.HumanSize(done)} / {AppPaths.HumanSize(total)}" : AppPaths.HumanSize(done);
                    UpdateProgress.Text = $"{pct:0}%  {sizeText}  {AppPaths.HumanSize(Math.Max(0, speed))}/s";
                });
            });

            bool ok;
            string detail;
            if (isZip)
            {
                var stage = Path.Combine(AppPaths.UpdateDir, "stage");
                UpdateStatus.Text = "下载完成，正在解压…";
                Updater.ExtractZip(dest, stage);
                UpdateStatus.Text = "正在替换程序并重启…";
                (ok, detail) = Updater.RestartAndInstallDirectory(stage);
            }
            else
            {
                UpdateStatus.Text = "下载完成，正在替换程序并重启…";
                (ok, detail) = Updater.RestartAndInstall(dest);
            }
            UpdateStatus.Text = ok ? "已安排替换并重启" : "替换失败：" + detail;
            if (!ok) HideUpdateProgress();
        }
        catch (Exception ex)
        {
            UpdateStatus.Text = "检查更新失败：" + ex.Message;
            HideUpdateProgress();
        }
        finally
        {
            UpdateButton.IsEnabled = true;
        }
    }

    private void HideUpdateProgress()
    {
        UpdateTrack.IsVisible = false;
        UpdateProgress.IsVisible = false;
        UpdateFill.WidthRequest = 0;
    }

    private void AppendLog(string message)
    {
        TechLog.Text += message + Environment.NewLine;
    }
}

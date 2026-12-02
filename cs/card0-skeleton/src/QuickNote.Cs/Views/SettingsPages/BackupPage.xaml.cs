using System;
using System.Globalization;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using QuickNote.Cs.Services;

namespace QuickNote.Cs.Views.SettingsPages
{
    /// <summary>
    /// 卡AB：配置备份 / 还原页。
    ///
    /// 页面只做三件事：收集参数、把状态显示出来、把真正的活交给 <see cref="ConfigBackupService"/>。
    /// 所有“会不会写盘”的判断都在服务里（校验全部通过才覆盖，覆盖前必留 .bak），
    /// 所以 selftest 可以绕开所有对话框直接调这两个公开方法。
    ///
    /// 主口令**不持久化**：只从 PasswordBox 现取。丢了主口令 ⇒ 那个加密包打不开，
    /// 但配置本身还能重配，不会牵连任何笔记（与“笔记加密”是两件事）。
    /// </summary>
    public partial class BackupPage : Page
    {
        public BackupPage()
        {
            InitializeComponent();
        }

        /// <summary>由 SettingsWindow 构造时注入（本页自己要发起导出/还原，必须拿到同一份配置对象）。</summary>
        public QuickNoteConfig Config { get; set; }

        /// <summary>远端相对路径（空 = 只备份本地）。</summary>
        public string RemotePath
        {
            get { return RemotePathBox == null ? string.Empty : QuickNoteConfig.NormalizeBackupRemotePath(RemotePathBox.Text); }
        }

        /// <summary>导出是否包含凭据。</summary>
        public bool IncludeSecrets
        {
            get { return IncludeSecretsBox != null && IncludeSecretsBox.IsChecked == true; }
        }

        /// <summary>本地保留份数（解析失败 / 越界都收敛到 1~50）。</summary>
        public int KeepLocalCopies
        {
            get
            {
                int value = 5;
                if (KeepCopiesBox != null)
                {
                    int parsed;
                    if (int.TryParse((KeepCopiesBox.Text ?? string.Empty).Trim(), NumberStyles.Integer,
                            CultureInfo.InvariantCulture, out parsed))
                    {
                        value = parsed;
                    }
                }
                return Math.Max(1, Math.Min(50, value));
            }
        }

        /// <summary>主口令（不落盘，只读 PasswordBox）。</summary>
        public string MasterPassword
        {
            get { return MasterPasswordBox == null ? string.Empty : (MasterPasswordBox.Password ?? string.Empty); }
        }

        /// <summary>装载配置里的 backup 节。</summary>
        public void LoadFromConfig(QuickNoteConfig config)
        {
            if (config == null) return;
            if (RemotePathBox != null) RemotePathBox.Text = QuickNoteConfig.NormalizeBackupRemotePath(config.BackupRemotePath);
            if (KeepCopiesBox != null)
            {
                KeepCopiesBox.Text = Math.Max(1, Math.Min(50, config.BackupKeepLocalCopies))
                    .ToString(CultureInfo.InvariantCulture);
            }
            if (IncludeSecretsBox != null) IncludeSecretsBox.IsChecked = config.BackupIncludeSecrets;

            string last = config.BackupLastExport ?? string.Empty;
            LastExportText.Text = string.IsNullOrEmpty(last) ? "尚未导出过。" : "上次导出：" + last;
        }

        /// <summary>导出（不含任何 UI 阻塞以外的东西；远端失败只体现在 RemoteNote）。</summary>
        public async Task<ConfigBackupExportResult> ExportNowAsync()
        {
            var options = new ConfigBackupOptions
            {
                RemotePath = RemotePath,
                IncludeSecrets = IncludeSecrets,
                KeepLocalCopies = KeepLocalCopies
            };

            // PBKDF2 100k 在本机约 0.5~1s，放后台线程跑，别把设置窗冻住
            ConfigBackupExportResult result = await Task.Run(async delegate
            {
                return await ConfigBackupService.ExportAsync(Config, options, MasterPassword).ConfigureAwait(false);
            }).ConfigureAwait(true);

            if (result.Ok && Config != null)
            {
                // 只有导出成功才记录 last_export；写盘失败不拦导出结果
                try
                {
                    Config.BackupRemotePath = RemotePath;
                    Config.BackupIncludeSecrets = IncludeSecrets;
                    Config.BackupKeepLocalCopies = KeepLocalCopies;
                    Config.BackupLastExport = result.ExportedAt.ToString("o", CultureInfo.InvariantCulture);
                    Config.Save();
                }
                catch (Exception ex)
                {
                    Log.Warn("备份：记录 last_export 失败：" + ex.Message);
                }

                if (LastExportText != null)
                {
                    LastExportText.Text = "上次导出：" + Config.BackupLastExport;
                }
            }

            return result;
        }

        /// <summary>只校验并展示摘要，不写任何文件。</summary>
        public ConfigBackupInspectResult InspectBackup(string path)
        {
            ConfigBackupInspectResult result = ConfigBackupService.Inspect(path, MasterPassword);
            SummaryText.Text = result.Ok
                ? Describe(result)
                : "无法读取该备份：" + result.Error;
            return result;
        }

        /// <summary>还原：校验 → 留 .bak → 覆盖。失败时返回 Ok=false，且磁盘上什么都没变。</summary>
        public ConfigBackupRestoreResult RestoreFrom(string path)
        {
            string configPath = Config == null ? null : Config.ConfigPath;
            ConfigBackupRestoreResult result = ConfigBackupService.Restore(path, MasterPassword, configPath);

            if (result.Ok)
            {
                SummaryText.Text = "已还原。导出时间：" + Safe(result.ExportedAt)
                                   + " · 版本：" + Safe(result.AppVersion)
                                   + " · 含凭据：" + (result.IncludesSecrets ? "是" : "否");
                StatusText.Text = "原配置已留档：" + result.BackupPath + "\n重启 QuickNote 后生效。";
            }
            else
            {
                SummaryText.Text = "还原失败：" + result.Error;
                StatusText.Text = "当前配置没有被改动（校验未通过时一个字节都不写）。";
            }

            return result;
        }

        // ---------------------------------------------------------------- 按钮

        private async void OnExportClick(object sender, RoutedEventArgs e)
        {
            try
            {
                StatusText.Text = "正在导出…";
                ConfigBackupExportResult result = await ExportNowAsync().ConfigureAwait(true);
                if (!result.Ok)
                {
                    StatusText.Text = "导出失败：" + result.Error;
                    ShowMessage("导出失败：" + result.Error, MessageBoxImage.Warning);
                    return;
                }

                string note = result.Encrypted ? "已导出（整包加密）。" : "已导出（不含凭据）。";
                note += "\n本地：" + result.LocalPath;
                if (result.Rotated > 0) note += "\n已按保留份数删除 " + result.Rotated + " 份最旧备份。";
                if (!string.IsNullOrEmpty(result.RemoteNote)) note += "\n远端：" + result.RemoteNote;
                StatusText.Text = note;
            }
            catch (Exception ex)
            {
                StatusText.Text = "导出异常：" + ex.Message;
                Log.Error("备份页：导出异常 " + ex);
            }
        }

        private void OnRestoreClick(object sender, RoutedEventArgs e)
        {
            try
            {
                var dialog = new OpenFileDialog
                {
                    Title = "选择配置备份",
                    Filter = "QuickNote 备份 (*.qnbak)|*.qnbak|所有文件 (*.*)|*.*",
                    CheckFileExists = true
                };
                if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;

                ConfigBackupInspectResult inspect = InspectBackup(dialog.FileName);
                if (!inspect.Ok)
                {
                    ShowMessage("这个备份用不了：" + inspect.Error, MessageBoxImage.Warning);
                    return;
                }

                MessageBoxResult confirm = ShowMessage(
                    "将用这个备份覆盖当前配置：\n\n" + Describe(inspect)
                    + "\n\n当前配置会先另存为 quicknote_config.json.bak-<时间戳>。继续？",
                    MessageBoxImage.Question, MessageBoxButton.YesNo);
                if (confirm != MessageBoxResult.Yes) return;

                ConfigBackupRestoreResult result = RestoreFrom(dialog.FileName);
                ShowMessage(result.Ok
                        ? "已还原。重启 QuickNote 后生效。\n原配置留档：" + result.BackupPath
                        : "还原失败：" + result.Error,
                    result.Ok ? MessageBoxImage.Information : MessageBoxImage.Warning);
            }
            catch (Exception ex)
            {
                StatusText.Text = "还原异常：" + ex.Message;
                Log.Error("备份页：还原异常 " + ex);
            }
        }

        // ---------------------------------------------------------------- 小工具

        private static string Describe(ConfigBackupInspectResult r)
        {
            return "导出时间：" + Safe(r.ExportedAt)
                   + "\n应用版本：" + Safe(r.AppVersion)
                   + "\n含凭据：" + (r.IncludesSecrets ? "是（已加密）" : "否")
                   + "\n加密：" + (r.Encrypted ? "是（QNB1 + PBKDF2/AES-CBC/HMAC）" : "否");
        }

        private static string Safe(string value)
        {
            return string.IsNullOrEmpty(value) ? "<未知>" : value;
        }

        private MessageBoxResult ShowMessage(string text, MessageBoxImage icon,
            MessageBoxButton buttons = MessageBoxButton.OK)
        {
            Window owner = Window.GetWindow(this);
            return owner == null
                ? MessageBox.Show(text, "备份与还原", buttons, icon)
                : MessageBox.Show(owner, text, "备份与还原", buttons, icon);
        }
    }
}

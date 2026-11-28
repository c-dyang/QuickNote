using System;
using System.Windows;
using System.Windows.Controls;
using QuickNote.Cs.Services;

namespace QuickNote.Cs.Views.SettingsPages
{
    /// <summary>
    /// 设置 · 缓存与诊断（temp_cache / temp_ttl_days / preview_w / preview_h /
    /// tree_position / float_alpha / toast_append / autostart / register_md）。
    ///
    /// 卡R0 追加：版本行（读程序集，不写死）与「检查更新」按钮。
    /// 按钮只负责发 <see cref="CheckUpdateRequested"/> —— 网络、Snackbar、更新对话框都归
    /// <see cref="QuickNote.Cs.Views.SettingsWindow"/>，页面本身不弹窗、不触网，selftest 才敢实例化它。
    /// </summary>
    public partial class DiagPage : Page
    {
        /// <summary>用户点了「检查更新」。宿主（SettingsWindow）订阅后走 UpdateCheck。</summary>
        public event Action CheckUpdateRequested;

        public DiagPage()
        {
            InitializeComponent();

            // 版本号的唯一真源是 csproj 的 InformationalVersion（→ AssemblyInformationalVersion）；
            // 这里**不许**写死「3.0.0」，否则发版必漏。
            if (VersionText != null)
            {
                VersionText.Text = "版本：" + AppVersion.Informational;
            }
        }

        /// <summary>把检查结果回写到按钮右侧（检查中 / 已是最新 / 失败原因）。</summary>
        public void SetCheckUpdateHint(string text)
        {
            if (CheckUpdateHint != null) CheckUpdateHint.Text = text ?? string.Empty;
        }

        private void OnCheckUpdateClick(object sender, RoutedEventArgs e)
        {
            Action handler = CheckUpdateRequested;
            if (handler == null)
            {
                // 没有宿主时明确记一条，别让按钮点了毫无反应还不留痕
                Log.Warn("设置·诊断：检查更新按钮未接线（页面不在 SettingsWindow 里）");
                return;
            }

            try
            {
                handler();
            }
            catch (Exception ex)
            {
                Log.Error("设置·诊断：检查更新抛异常 " + ex);
            }
        }

        private void OnFloatAlphaChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (FloatAlphaText != null)
            {
                FloatAlphaText.Text = ((int)Math.Round(e.NewValue * 100)) + "%";
            }
        }
    }
}

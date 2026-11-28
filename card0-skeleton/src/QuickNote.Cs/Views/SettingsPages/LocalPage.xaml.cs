using System;
using System.Windows;
using System.Windows.Controls;
using QuickNote.Cs.Services;
using FileStore;

namespace QuickNote.Cs.Views.SettingsPages
{
    /// <summary>
    /// 设置 · 本地与远端（local_root / webdav 四子键）。
    /// 页面只管控件与两个「带副作用」的按钮（选目录 / 测连接）；校验与写盘仍在 SettingsWindow。
    /// </summary>
    public partial class LocalPage : Page
    {
        public LocalPage()
        {
            InitializeComponent();
        }

        private void OnBrowseLocalRootClick(object sender, RoutedEventArgs e)
        {
            using (var dialog = new System.Windows.Forms.FolderBrowserDialog())
            {
                dialog.Description = "选择本地笔记根目录";
                dialog.ShowNewFolderButton = true;
                if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                {
                    RootBox.Text = dialog.SelectedPath;
                }
            }
        }

        private async void OnTestWebDavClick(object sender, RoutedEventArgs e)
        {
            string url = (WebDavUrlBox.Text ?? string.Empty).Trim();
            string user = (WebDavUserBox.Text ?? string.Empty).Trim();
            string password = WebDavPasswordBox.Password ?? string.Empty;
            string root = (WebDavRootBox.Text ?? string.Empty).Trim();

            if (url.Length == 0 || user.Length == 0 || root.Length == 0)
            {
                MessageBox.Show(Window.GetWindow(this),
                    "远端配置不完整（需要 url + user + root）",
                    "测试连接", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            try
            {
                IFileStore store = new FileStoreFactory().CreateWebDav(url, user, password, root);
                var entries = await store.ListAsync(string.Empty);
                MessageBox.Show(Window.GetWindow(this), "连接成功，根目录 " + entries.Count + " 项",
                    "测试连接", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                Log.Warn("设置：测试 WebDAV 失败 " + ex.Message);
                MessageBox.Show(Window.GetWindow(this), "连接失败：" + ex.Message,
                    "测试连接", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
    }
}

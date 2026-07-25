using System.Windows;

namespace VisionInspection.Views
{
    /// <summary>
    /// 图像源切换弹窗：共用图片 / 独立图片（单张或文件夹）
    /// </summary>
    public partial class ImageSourceDialog : Window
    {
        /// <summary>图像源结果："shared"=共用，非空路径=独立图片文件或文件夹</summary>
        public string ImageSource { get; private set; }

        /// <summary>是否是文件夹模式</summary>
        public bool IsFolder { get; private set; }

        /// <summary>上次单张图片路径（由 MainWindow 传入）</summary>
        public string LastImagePath { get; set; }

        /// <summary>上次文件夹路径（由 MainWindow 传入）</summary>
        public string LastFolderPath { get; set; }

        private string _selectedPath;

        public ImageSourceDialog(string currentSource)
        {
            InitializeComponent();

            if (currentSource == "shared")
            {
                RbShared.IsChecked = true;
            }
            else
            {
                RbIndependent.IsChecked = true;
                _selectedPath = currentSource;
                TxtPath.Text = currentSource;
            }
        }

        private void OnSourceChanged(object sender, RoutedEventArgs e)
        {
            PathGroup.Visibility = RbIndependent.IsChecked == true
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        private void BtnPickImage_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new System.Windows.Forms.OpenFileDialog
            {
                Title = "选择独立图像",
                Filter = "图片|*.bmp;*.jpg;*.jpeg;*.png;*.tif;*.tiff",
                InitialDirectory = LastImagePath ?? LastFolderPath ?? ""
            };
            if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
            {
                _selectedPath = dlg.FileName;
                TxtPath.Text = dlg.FileName;
                IsFolder = false;
            }
        }

        private void BtnPickFolder_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new System.Windows.Forms.FolderBrowserDialog
            {
                Description = "选择图片文件夹",
                SelectedPath = LastFolderPath ?? LastImagePath ?? ""
            };
            if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
            {
                _selectedPath = dlg.SelectedPath;
                TxtPath.Text = dlg.SelectedPath;
                IsFolder = true;
            }
        }

        private void BtnConfirm_Click(object sender, RoutedEventArgs e)
        {
            if (RbShared.IsChecked == true)
            {
                ImageSource = "shared";
                IsFolder = false;
            }
            else
            {
                if (string.IsNullOrEmpty(_selectedPath))
                {
                    MessageBox.Show("请先选择图片文件或文件夹", "提示",
                        MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }
                ImageSource = _selectedPath;
            }

            this.DialogResult = true;
            this.Close();
        }

        private void BtnCancel_Click(object sender, RoutedEventArgs e)
        {
            this.DialogResult = false;
            this.Close();
        }
    }
}

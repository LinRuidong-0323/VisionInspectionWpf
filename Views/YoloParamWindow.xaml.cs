using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using VisionInspection.Services;

namespace VisionInspection.Views
{
    /// <summary>
    /// YOLO 参数设置窗口：良品判定开关 + 每类缺陷的阈值和数量上限
    /// </summary>
    public partial class YoloParamWindow : Window
    {
        private readonly YoloService _yoloSvc;
        private readonly string _stationName;
        private readonly int _stationIndex;
        private readonly MainWindow _mainWindow;

        public YoloParamWindow(YoloService yoloSvc, string stationName, int stationIndex, MainWindow mainWindow)
        {
            InitializeComponent();
            _yoloSvc = yoloSvc;
            _stationName = stationName;
            _stationIndex = stationIndex;
            _mainWindow = mainWindow;
            Title = string.Format("深度学习参数设置 - {0}", stationName);

            LoadParams();
        }

        private void LoadParams()
        {
            // 良品判定模式
            ChkLiangpinMode.IsChecked = _yoloSvc.UseLiangpinMode;
            TxtLiangpinThreshold.Text = _yoloSvc.LiangpinThreshold.ToString("F2");
            PanelLiangpin.Visibility = _yoloSvc.UseLiangpinMode
                ? Visibility.Visible : Visibility.Collapsed;

            // 缺陷类型列表（排除良品类）
            var defectClasses = _yoloSvc.ClassNames
                .Where(c => !_yoloSvc.NonDefectClassNames.Contains(c))
                .ToList();

            PanelDefects.Children.Clear();
            foreach (var className in defectClasses)
            {
                double threshold = _yoloSvc.GetClassThreshold(className);
                int maxCount = _yoloSvc.GetClassMaxCount(className);

                var row = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Margin = new Thickness(0, 3, 0, 3)
                };

                row.Children.Add(new TextBlock
                {
                    Text = className,
                    Width = 80,
                    FontSize = 12,
                    FontWeight = FontWeights.Bold,
                    VerticalAlignment = VerticalAlignment.Center
                });

                row.Children.Add(new TextBlock
                {
                    Text = "判定阈值:",
                    FontSize = 11,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(8, 0, 4, 0)
                });

                var txtThreshold = new TextBox
                {
                    Text = threshold.ToString("F2"),
                    Width = 50,
                    FontSize = 11,
                    Tag = className + "_threshold"
                };
                row.Children.Add(txtThreshold);

                row.Children.Add(new TextBlock
                {
                    Text = "数量上限:",
                    FontSize = 11,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(12, 0, 4, 0)
                });

                var txtMaxCount = new TextBox
                {
                    Text = maxCount.ToString(),
                    Width = 40,
                    FontSize = 11,
                    Tag = className + "_maxcount"
                };
                row.Children.Add(txtMaxCount);

                var btnSave = new Button
                {
                    Content = "保存",
                    Width = 50,
                    Height = 24,
                    FontSize = 11,
                    Margin = new Thickness(8, 0, 0, 0),
                    Tag = className
                };
                btnSave.Click += (s, e) =>
                {
                    SaveClassParam(className, txtThreshold.Text, txtMaxCount.Text);
                };
                row.Children.Add(btnSave);

                PanelDefects.Children.Add(row);
            }
        }

        private void SaveClassParam(string className, string thresholdText, string maxCountText, bool showPrompt = true)
        {
            if (double.TryParse(thresholdText, out double th))
                _yoloSvc.SetClassThreshold(className, th);
            if (int.TryParse(maxCountText, out int mc))
                _yoloSvc.SetClassMaxCount(className, mc);
            _mainWindow?.SaveYoloParamsToStationConfig(_stationIndex, _yoloSvc);
            if (showPrompt)
                MessageBox.Show(string.Format("{0} 参数已保存", className), "提示",
                    MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private void BtnSaveAll_Click(object sender, RoutedEventArgs e)
        {
            // 保存良品模式
            _yoloSvc.UseLiangpinMode = ChkLiangpinMode.IsChecked == true;
            if (double.TryParse(TxtLiangpinThreshold.Text, out double lt))
                _yoloSvc.LiangpinThreshold = lt;

            // 保存所有缺陷参数
            foreach (var child in PanelDefects.Children)
            {
                if (child is StackPanel row)
                {
                    string className = null;
                    string thresholdText = null;
                    string maxCountText = null;

                    foreach (var c in row.Children)
                    {
                        if (c is Button btn && btn.Tag is string tag)
                            className = tag;
                        else if (c is TextBox tb && tb.Tag is string tbtag)
                        {
                            if (tbtag.EndsWith("_threshold")) thresholdText = tb.Text;
                            else if (tbtag.EndsWith("_maxcount")) maxCountText = tb.Text;
                        }
                    }

                    if (!string.IsNullOrEmpty(className))
                        SaveClassParam(className, thresholdText, maxCountText, false);
                }
            }

            // 持久化到配置文件
            _mainWindow?.SaveYoloParamsToStationConfig(_stationIndex, _yoloSvc);
            MessageBox.Show("参数保存成功", "提示",
                MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private void BtnClose_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }

        private void ChkLiangpinMode_Changed(object sender, RoutedEventArgs e)
        {
            PanelLiangpin.Visibility = ChkLiangpinMode.IsChecked == true
                ? Visibility.Visible : Visibility.Collapsed;
        }
    }
}

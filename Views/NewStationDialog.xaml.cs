using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using VisionInspection.Models;

namespace VisionInspection.Views
{
    /// <summary>
    /// 新增工位弹窗：算法模式、图像来源、通讯地址
    /// </summary>
    public partial class NewStationDialog : Window
    {
        /// <summary>地址列表绑定源</summary>
        public ObservableCollection<AddressEntry> AddressEntries { get; set; }
            = new ObservableCollection<AddressEntry>();

        /// <summary>用户选择的检测模式</summary>
        public DetectionMode SelectedMode { get; private set; } = DetectionMode.VisionPro;

        /// <summary>用户选择的图像源（"shared" 或空）</summary>
        public string SelectedImageSource { get; private set; } = "shared";

        /// <summary>用户填写的地址列表</summary>
        public System.Collections.Generic.List<string> Addresses { get; private set; }
            = new System.Collections.Generic.List<string>();

        public NewStationDialog()
        {
            InitializeComponent();
            AddressList.ItemsSource = AddressEntries;
        }

        private void BtnAddAddress_Click(object sender, RoutedEventArgs e)
        {
            AddressEntries.Add(new AddressEntry { Value = "" });
        }

        private void BtnRemoveAddress_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.Tag is AddressEntry entry)
                AddressEntries.Remove(entry);
        }

        private void BtnConfirm_Click(object sender, RoutedEventArgs e)
        {
            SelectedMode = RbYolo.IsChecked == true
                ? DetectionMode.Yolo
                : DetectionMode.VisionPro;

            SelectedImageSource = RbIndependent.IsChecked == true
                ? ""  // 独立图片（空字符串，后续弹窗选择具体路径）
                : "shared";

            Addresses = AddressEntries
                .Where(a => !string.IsNullOrWhiteSpace(a.Value))
                .Select(a => a.Value.Trim())
                .ToList();

            this.DialogResult = true;
            this.Close();
        }

        private void BtnCancel_Click(object sender, RoutedEventArgs e)
        {
            this.DialogResult = false;
            this.Close();
        }
    }

    /// <summary>
    /// 地址条目（用于 ListBox 绑定）
    /// </summary>
    public class AddressEntry : INotifyPropertyChanged
    {
        private string _value;
        public string Value
        {
            get => _value;
            set { _value = value; OnPropertyChanged(nameof(Value)); }
        }

        public event PropertyChangedEventHandler PropertyChanged;
        protected void OnPropertyChanged(string name) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}

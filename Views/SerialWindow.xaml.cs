using System;
using System.Collections.ObjectModel;
using System.IO.Ports;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using VisionInspection.Models;
using VisionInspection.Services;
using VisionInspection.Utils;

namespace VisionInspection.Views
{
    public partial class SerialWindow : Window
    {
        private ICommunicationService _commService;
        private ObservableCollection<CommLogRow> _rows = new ObservableCollection<CommLogRow>();

        public Func<string, int, Parity, int, StopBits, string, ICommunicationService> ReconfigureAndStart { get; set; }
        public Action StopService { get; set; }

        public SerialWindow(ICommunicationService commService, SerialConfig currentConfig)
        {
            InitializeComponent();
            GridLog.ItemsSource = _rows;
            RefreshPorts();
            LoadConfig(currentConfig);
            BindCommService(commService);
        }

        private void RefreshPorts()
        {
            string selected = CmbPort.SelectedItem as string;
            CmbPort.Items.Clear();
            foreach (string name in SerialPort.GetPortNames())
                CmbPort.Items.Add(name);
            if (CmbPort.Items.Count > 0)
            {
                if (selected != null && CmbPort.Items.Contains(selected))
                    CmbPort.SelectedItem = selected;
                else
                    CmbPort.SelectedIndex = 0;
            }
        }

        private void LoadConfig(SerialConfig cfg)
        {
            if (cfg == null) return;
            // Set port if available
            for (int i = 0; i < CmbPort.Items.Count; i++)
            {
                if ((CmbPort.Items[i] as string) == cfg.PortName)
                {
                    CmbPort.SelectedIndex = i;
                    break;
                }
            }
            // BaudRate
            for (int i = 0; i < CmbBaud.Items.Count; i++)
            {
                if ((CmbBaud.Items[i] as ComboBoxItem)?.Content?.ToString() == cfg.BaudRate.ToString())
                {
                    CmbBaud.SelectedIndex = i;
                    break;
                }
            }
            // DataBits
            for (int i = 0; i < CmbDataBits.Items.Count; i++)
            {
                if ((CmbDataBits.Items[i] as ComboBoxItem)?.Content?.ToString() == cfg.DataBits.ToString())
                {
                    CmbDataBits.SelectedIndex = i;
                    break;
                }
            }
            // StopBits
            CmbStopBits.SelectedIndex = GetStopBitsIndex(cfg.StopBits);
            // Parity
            CmbParity.SelectedIndex = GetParityIndex(cfg.Parity);
            // Encoding
            CmbEncoding.SelectedIndex = 0;
            // Advanced
            TxtStartDelim.Text = cfg.StartDelimiter ?? "";
            TxtEndDelim.Text = cfg.EndDelimiter ?? "";
            TxtSeparator.Text = cfg.Separator ?? "";
        }

        private int GetStopBitsIndex(StopBits sb)
        {
            switch (sb)
            {
                case StopBits.OnePointFive: return 1;
                case StopBits.Two: return 2;
                default: return 0;
            }
        }

        private int GetParityIndex(Parity p)
        {
            switch (p)
            {
                case Parity.Odd: return 1;
                case Parity.Even: return 2;
                default: return 0;
            }
        }

        public void BindCommService(ICommunicationService service)
        {
            if (_commService != null)
            {
                _commService.OnDataReceived -= OnData;
                _commService.OnDataSent -= OnData;
                _commService.OnStatusChanged -= OnStatus;
                _commService.OnError -= OnError;
            }
            _commService = service;
            if (_commService != null)
            {
                _commService.OnDataReceived += OnData;
                _commService.OnDataSent += OnData;
                _commService.OnStatusChanged += OnStatus;
                _commService.OnError += OnError;
                UpdateButtons(_commService.IsRunning);
            }
        }

        private void OnData(string source, byte[] data)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                string hex = ByteFormatHelper.BytesToHexString(data);
                string ascii = ByteFormatHelper.BytesToReadableAscii(data);
                _rows.Insert(0, new CommLogRow
                {
                    Time = DateTime.Now.ToString("HH:mm:ss.fff"),
                    Direction = (source == "SEND" ? "SEND" : "RECV"),
                    Hex = hex,
                    Ascii = ascii
                });
                while (_rows.Count > 1000) _rows.RemoveAt(_rows.Count - 1);
                TxtDetail.AppendText(
                    "[" + DateTime.Now.ToString("HH:mm:ss.fff") + "] " +
                    (source == "SEND" ? "SEND" : "RECV") + ": " + hex + "\n");
                TxtDetail.ScrollToEnd();
            }));
        }

        private void OnStatus(bool running)
        {
            Dispatcher.BeginInvoke(new Action(() => UpdateButtons(running)));
        }

        private void OnError(string msg)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                TxtDetail.AppendText("[" + DateTime.Now.ToString("HH:mm:ss.fff") + "] ERROR: " + msg + "\n");
                TxtDetail.ScrollToEnd();
            }));
        }

        private void UpdateButtons(bool running)
        {
            BtnStart.IsEnabled = !running;
            BtnStop.IsEnabled = running;
        }

        private void BtnRefresh_Click(object s, RoutedEventArgs e)
        {
            RefreshPorts();
        }

        private void BtnStart_Click(object s, RoutedEventArgs e)
        {
            if (CmbPort.SelectedItem == null) return;

            string portName = CmbPort.SelectedItem.ToString();
            int.TryParse((CmbBaud.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "115200", out int baud);
            int.TryParse((CmbDataBits.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "8", out int dataBits);
            Parity parity = GetSelectedParity();
            StopBits stopBits = GetSelectedStopBits();
            string encoding = (CmbEncoding.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "ASCII";

            StopService?.Invoke();

            if (ReconfigureAndStart != null)
            {
                var svc = ReconfigureAndStart(portName, baud, parity, dataBits, stopBits, encoding);
                if (svc != null)
                {
                    BindCommService(svc);
                    svc.Start();
                }
            }
        }

        private void BtnStop_Click(object s, RoutedEventArgs e)
        {
            _commService?.Stop();
        }

        private void BtnSend_Click(object s, RoutedEventArgs e)
        {
            if (!string.IsNullOrEmpty(TxtSend.Text))
            {
                _commService?.Send(TxtSend.Text);
                TxtSend.Clear();
            }
        }

        private void TxtSend_KeyDown(object s, KeyEventArgs e)
        {
            if (e.Key == Key.Enter) BtnSend_Click(s, null);
        }

        private void BtnAdvanced_Click(object s, RoutedEventArgs e)
        {
            PanelAdvanced.Visibility = PanelAdvanced.Visibility == Visibility.Visible
                ? Visibility.Collapsed : Visibility.Visible;
            BtnAdvanced.Content = PanelAdvanced.Visibility == Visibility.Visible ? "▾ 高级" : "▸ 高级";
        }

        private void BtnClear_Click(object s, RoutedEventArgs e)
        {
            _rows.Clear();
            TxtDetail.Clear();
        }

        private void Window_Closed(object s, EventArgs e)
        {
            if (_commService != null)
            {
                _commService.OnDataReceived -= OnData;
                _commService.OnDataSent -= OnData;
                _commService.OnStatusChanged -= OnStatus;
                _commService.OnError -= OnError;
            }
        }

        private Parity GetSelectedParity()
        {
            var content = (CmbParity.SelectedItem as ComboBoxItem)?.Content?.ToString();
            if (content == "Odd") return Parity.Odd;
            if (content == "Even") return Parity.Even;
            return Parity.None;
        }

        private StopBits GetSelectedStopBits()
        {
            var content = (CmbStopBits.SelectedItem as ComboBoxItem)?.Content?.ToString();
            if (content == "1.5") return StopBits.OnePointFive;
            if (content == "2") return StopBits.Two;
            return StopBits.One;
        }
    }
}
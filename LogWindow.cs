using System.Windows;
using System.Collections.ObjectModel;
using Microsoft.Win32;
using System.IO;

namespace MSWdownloader
{
    public class LogWindow : Window
    {
        private System.Windows.Controls.ListBox _logListBox;
        private ObservableCollection<string> _items = new ObservableCollection<string>();

        public LogWindow()
        {
            Title = "Application Logs";
            Width = 800;
            Height = 600;

            var dock = new System.Windows.Controls.DockPanel();

            var topPanel = new System.Windows.Controls.StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, HorizontalAlignment = System.Windows.HorizontalAlignment.Right, Margin = new System.Windows.Thickness(5) };
            var clearBtn = new System.Windows.Controls.Button { Content = "Clear", Margin = new System.Windows.Thickness(2) };
            var saveBtn = new System.Windows.Controls.Button { Content = "Save", Margin = new System.Windows.Thickness(2) };
            var closeBtn = new System.Windows.Controls.Button { Content = "Close", Margin = new System.Windows.Thickness(2) };

            clearBtn.Click += ClearButton_Click;
            saveBtn.Click += SaveButton_Click;
            closeBtn.Click += (s, e) => Close();

            topPanel.Children.Add(clearBtn);
            topPanel.Children.Add(saveBtn);
            topPanel.Children.Add(closeBtn);
            System.Windows.Controls.DockPanel.SetDock(topPanel, System.Windows.Controls.Dock.Top);
            dock.Children.Add(topPanel);

            _logListBox = new System.Windows.Controls.ListBox { Margin = new System.Windows.Thickness(5), FontFamily = new System.Windows.Media.FontFamily("Consolas") };
            _logListBox.ItemsSource = _items;

            foreach (var l in Logger.GetAll()) _items.Add(l);

            Logger.OnLog += Logger_OnLog;
            this.Closed += (s, e) => Logger.OnLog -= Logger_OnLog;

            dock.Children.Add(_logListBox);
            this.Content = dock;
        }

        private void Logger_OnLog(string line)
        {
            Dispatcher.Invoke(() =>
            {
                _items.Add(line);
                _logListBox.ScrollIntoView(line);
            });
        }

        private void ClearButton_Click(object sender, RoutedEventArgs e)
        {
            Logger.Clear();
            _items.Clear();
        }

        private void SaveButton_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new Microsoft.Win32.SaveFileDialog() { Filter = "Text Files|*.txt", FileName = "mswdownloader_log.txt" };
            if (dlg.ShowDialog() == true)
            {
                try
                {
                    File.WriteAllLines(dlg.FileName, _items);
                }
                catch { }
            }
        }
    }
}

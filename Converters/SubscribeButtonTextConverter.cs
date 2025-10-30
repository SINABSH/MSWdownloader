using System;
using System.Globalization;
using System.Windows.Data;

namespace MSWdownloader
{
    public class SubscribeButtonTextConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is DownloadState ds)
            {
                return ds switch
                {
                    DownloadState.Downloading => "Downloading...",
                    DownloadState.Downloaded => "Downloaded",
                    DownloadState.UpdateAvailable => "Update",
                    _ => "Download",
                };
            }

            return "Download";
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            throw new NotImplementedException();
        }
    }
}

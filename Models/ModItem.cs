using System.ComponentModel;

namespace MSWdownloader
{
    public enum DownloadState
    {
        NotDownloaded,
        Downloading,
        Downloaded,
        UpdateAvailable
    }

    public class ModItem : INotifyPropertyChanged
    {
        private string _name;
        private string _author;
        private bool _isSubscribed;
        private string _workshopId;
        private string _thumbnailUrl;
        private string _version;
        private string _localVersion;
        private DownloadState _state = DownloadState.NotDownloaded;
        private double _progress;
        private string _lastUpdated;

        public string Name { get => _name; set { _name = value; OnPropertyChanged(nameof(Name)); } }
        public string Author { get => _author; set { _author = value; OnPropertyChanged(nameof(Author)); } }
        public bool IsSubscribed { get => _isSubscribed; set { _isSubscribed = value; OnPropertyChanged(nameof(IsSubscribed)); } }

        public string WorkshopId { get => _workshopId; set { _workshopId = value; OnPropertyChanged(nameof(WorkshopId)); } }
        public string ThumbnailUrl { get => _thumbnailUrl; set { _thumbnailUrl = value; OnPropertyChanged(nameof(ThumbnailUrl)); } }
        public string Version { get => _version; set { _version = value; OnPropertyChanged(nameof(Version)); } }
        public string LocalVersion { get => _localVersion; set { _localVersion = value; OnPropertyChanged(nameof(LocalVersion)); } }

        public DownloadState State { get => _state; set { _state = value; OnPropertyChanged(nameof(State)); } }

        // 0..100
        public double Progress { get => _progress; set { _progress = value; OnPropertyChanged(nameof(Progress)); } }

        // string representation of last updated time from workshop
        public string LastUpdated { get => _lastUpdated; set { _lastUpdated = value; OnPropertyChanged(nameof(LastUpdated)); } }

        public event PropertyChangedEventHandler? PropertyChanged;
        protected void OnPropertyChanged(string propertyName) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}

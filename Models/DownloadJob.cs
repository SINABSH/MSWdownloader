using System.Threading;

namespace MSWdownloader
{
    public class DownloadJob
    {
        public ModItem Mod { get; }
        public CancellationTokenSource Cts { get; }
        public bool IsRunning { get; set; }

        public DownloadJob(ModItem mod)
        {
            Mod = mod;
            Cts = new CancellationTokenSource();
            IsRunning = false;
        }

        public void Cancel() => Cts.Cancel();
    }
}

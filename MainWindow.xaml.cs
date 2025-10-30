using MahApps.Metro.Controls;
using Microsoft.Win32;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Forms;
using System.Net.Http;
using System.Threading.Tasks;
using System.Text.RegularExpressions;
using System;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Text.Json;
using System.Xml.Linq;
using System.Collections.Generic;
using HtmlAgilityPack;
using System.Threading;
using System.IO.Compression;
using System.Text;
using System.Net;
using System.Windows.Media.Imaging;

namespace MSWdownloader
{
    public partial class MainWindow : MetroWindow
    {
        public ObservableCollection<ModItem> Mods { get; } = new ObservableCollection<ModItem>();
        private List<ModItem> _allMods = new List<ModItem>();
        private AppSettings _settings;
        private HttpClient _http;

        private int _currentPage = 1;
        private int _numPerPage = 30; // default
        private string _currentAppId = string.Empty; // selected game appid as string
        private string _selectedGameName = string.Empty;

        // mod-search (API)
        private string _modSearchTerm = string.Empty;
        private int _modSearchPage = 1;
        private int _modSearchPerPage = 30;

        // search (store)
        private ObservableCollection<SearchResult> _searchResults = new ObservableCollection<SearchResult>();
        private CancellationTokenSource? _searchDebounceCts;

        // simple single-concurrency queue of jobs
        private Queue<DownloadJob> _downloadQueue = new Queue<DownloadJob>();
        private bool _isDownloading = false;
        private ObservableCollection<DownloadJob> _downloadJobs = new ObservableCollection<DownloadJob>();

        private LogWindow? _logWindow;

        public MainWindow()
        {
            InitializeComponent();
            DataContext = this;

            _settings = AppSettings.Load();
            _http = new HttpClient();
            try { _http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64)"); } catch { }
            _http.Timeout = TimeSpan.FromSeconds(20);

            // wire logger to the main window log list
            Logger.OnLog += (s) => Dispatcher.Invoke(() => DownloadLogList.Items.Add(s));

            // bind queue list to observable collection
            DownloadQueueList.ItemsSource = _downloadJobs;

            // bind game search list
            GameSearchResultsList.ItemsSource = _searchResults;

            // restore saved settings for last selected game folder
            if (!string.IsNullOrEmpty(_settings.LastAppId) && _settings.AppFolders.TryGetValue(_settings.LastAppId, out var path))
            {
                GameFolderPathTextBox.Text = path;
            }

            // design-time sample
            var sample = new ModItem { Name = "Mod 1", Author = "Author1", WorkshopId = "1111111", ThumbnailUrl = "https://via.placeholder.com/300x140.png?text=Mod+1", Version = "1.0", State = DownloadState.NotDownloaded };
            Mods.Add(sample);
            _allMods.Add(sample);

            // start background ensure of SteamCMD (auto-download if missing)
            _ = EnsureSteamCmdAsync();

            Logger.Log("Application started");
        }

        private void OnNextSelectFolder_Click(object sender, RoutedEventArgs e)
        {
            // Ensure a game has been selected (via search)
            if (string.IsNullOrEmpty(_currentAppId))
            {
                System.Windows.MessageBox.Show("Please select a game before choosing a folder.", "Error", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            using var dialog = new FolderBrowserDialog();
            if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
            {
                GameFolderPathTextBox.Text = dialog.SelectedPath;
                // Save mapping for the currently selected game id
                _settings.AppFolders[_currentAppId] = dialog.SelectedPath;
                _settings.LastAppId = _currentAppId;
                _settings.Save();
                Logger.Log($"Saved game folder for {_currentAppId}: {dialog.SelectedPath}");
            }
        }

        private void BrowseGameFolder_Click(object sender, RoutedEventArgs e)
        {
            using var dialog = new FolderBrowserDialog();
            if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
            {
                GameFolderPathTextBox.Text = dialog.SelectedPath;
                if (!string.IsNullOrEmpty(_currentAppId))
                {
                    _settings.AppFolders[_currentAppId] = dialog.SelectedPath;
                    _settings.LastAppId = _currentAppId;
                    _settings.Save();
                    Logger.Log($"Saved game folder for {_currentAppId}: {dialog.SelectedPath}");
                }
            }
        }

        // Mod search using Steam Web API (IPublishedFileService/QueryFiles)
        private async Task SearchWorkshopApiAsync(string term, int page = 1, int perPage = 30)
        {
            if (string.IsNullOrEmpty(_currentAppId))
            {
                Dispatcher.Invoke(() => System.Windows.MessageBox.Show("Select a game first."));
                return;
            }

            try
            {
                Logger.Log($"Searching workshop via API for '{term}' (page {page})...");

                var url = "https://api.steampowered.com/IPublishedFileService/QueryFiles/v1/";

                // QueryFiles expects a JSON body. Ensure appid is numeric.
                int appidInt = 0;
                if (!int.TryParse(_currentAppId, out appidInt))
                {
                    // try to extract digits
                    var digits = new string(_currentAppId.Where(char.IsDigit).ToArray());
                    int.TryParse(digits, out appidInt);
                }

                var payload = new Dictionary<string, object>
                {
                    ["query_type"] = 0,
                    ["appid"] = appidInt,
                    ["search_text"] = term,
                    ["page"] = page,
                    ["numperpage"] = perPage
                };

                var jsonPayload = JsonSerializer.Serialize(payload);
                using var content = new StringContent(jsonPayload, Encoding.UTF8, "application/json");
                // ensure we accept json
                if (!_http.DefaultRequestHeaders.Accept.Any(h => h.MediaType == "application/json"))
                    _http.DefaultRequestHeaders.Accept.Add(new System.Net.Http.Headers.MediaTypeWithQualityHeaderValue("application/json"));

                using var resp = await _http.PostAsync(url, content).ConfigureAwait(false);

                if (!resp.IsSuccessStatusCode)
                {
                    // API refused; fallback to HTML scraping
                    Logger.Log($"Workshop API returned {((int)resp.StatusCode)}: {resp.ReasonPhrase}; falling back to HTML browse scraping.");
                    var fallback = await FetchWorkshopPageAsync(_currentAppId, page, perPage, term).ConfigureAwait(false);
                    if (fallback != null && fallback.Length > 0)
                    {
                        if (page == 1)
                        {
                            Dispatcher.Invoke(() =>
                            {
                                Mods.Clear();
                                _allMods.Clear();
                            });
                        }

                        Dispatcher.Invoke(() =>
                        {
                            foreach (var m in fallback)
                            {
                                _allMods.Add(m);
                                Mods.Add(m);
                            }
                        });

                        Logger.Log($"Fallback browse returned {fallback.Length} items (page {page}).");
                        return;
                    }
                    else
                    {
                        Logger.Log("Fallback browse returned no items.");
                        Dispatcher.Invoke(() => StatusTextBlock.Text = "Mod search failed");
                        return;
                    }
                }

                resp.EnsureSuccessStatusCode();
                var json = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);

                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                if (root.TryGetProperty("response", out var respEl))
                {
                    // The API may return results in several possible array properties; try common ones
                    JsonElement arrEl;
                    if (respEl.TryGetProperty("publishedfiledetails", out arrEl) || respEl.TryGetProperty("results", out arrEl) || respEl.TryGetProperty("files", out arrEl))
                    {
                        var list = new List<ModItem>();

                        foreach (var item in arrEl.EnumerateArray())
                        {
                            var id = item.TryGetProperty("publishedfileid", out var idp) ? idp.GetString() ?? string.Empty : (item.TryGetProperty("publishedfileid", out idp) ? idp.GetString() ?? string.Empty : string.Empty);
                            if (string.IsNullOrEmpty(id)) id = item.TryGetProperty("publishedfileid", out var id2) ? id2.GetString() ?? string.Empty : string.Empty;

                            var title = item.TryGetProperty("title", out var t) ? t.GetString() ?? string.Empty : item.TryGetProperty("file_name", out var fn) ? fn.GetString() ?? string.Empty : string.Empty;
                            var preview = item.TryGetProperty("preview_url", out var p) ? p.GetString() ?? string.Empty : item.TryGetProperty("preview_file", out var pf) ? pf.GetString() ?? string.Empty : string.Empty;
                            var author = item.TryGetProperty("creator", out var cr) ? cr.GetString() ?? string.Empty : string.Empty;

                            long timeUpdated = 0;
                            if (item.TryGetProperty("time_updated", out var tu) && tu.ValueKind == JsonValueKind.Number)
                            {
                                try { timeUpdated = tu.GetInt64(); } catch { }
                            }
                            var updated = timeUpdated > 0 ? DateTimeOffset.FromUnixTimeSeconds(timeUpdated).UtcDateTime.ToString("o") : DateTime.UtcNow.ToString("o");

                            if (!string.IsNullOrEmpty(id))
                            {
                                var mod = new ModItem
                                {
                                    WorkshopId = id,
                                    Name = title,
                                    ThumbnailUrl = preview,
                                    Author = author,
                                    Version = updated,
                                    LastUpdated = updated,
                                    State = DownloadState.NotDownloaded
                                };
                                list.Add(mod);
                            }
                        }

                        // If page == 1, clear previous search results
                        if (page == 1)
                        {
                            Dispatcher.Invoke(() =>
                            {
                                Mods.Clear();
                                _allMods.Clear();
                            });
                        }

                        Dispatcher.Invoke(() =>
                        {
                            foreach (var m in list)
                            {
                                _allMods.Add(m);
                                Mods.Add(m);
                            }
                        });

                        Logger.Log($"Workshop API search returned {list.Count} items (page {page}).");
                        return;
                    }
                }

                Logger.Log("Workshop API returned no usable results structure.");
            }
            catch (Exception ex)
            {
                Logger.Log($"Workshop API search failed: {ex.Message}");
                // fallback to HTML scraping
                try
                {
                    Dispatcher.Invoke(() => StatusTextBlock.Text = "API failed, falling back to browse scraping...");
                    var fallback = await FetchWorkshopPageAsync(_currentAppId, page, perPage, term).ConfigureAwait(false);
                    if (fallback != null && fallback.Length > 0)
                    {
                        if (page == 1)
                        {
                            Dispatcher.Invoke(() =>
                            {
                                Mods.Clear();
                                _allMods.Clear();
                            });
                        }

                        Dispatcher.Invoke(() =>
                        {
                            foreach (var m in fallback)
                            {
                                _allMods.Add(m);
                                Mods.Add(m);
                            }
                        });

                        Logger.Log($"Fallback browse returned {fallback.Length} items (page {page}).");
                        return;
                    }
                }
                catch (Exception fex)
                {
                    Logger.Log($"Fallback browse also failed: {fex.Message}");
                }

                Dispatcher.Invoke(() => StatusTextBlock.Text = "Mod search failed");
            }
        }

        // Mod search (static phrase -> now uses API)
        private async void OnModSearch_Click(object sender, RoutedEventArgs e)
        {
            var modBox = this.FindName("ModSearchTextBox") as System.Windows.Controls.TextBox;
            var phrase = modBox?.Text?.Trim();
            if (string.IsNullOrEmpty(phrase))
            {
                // restore all loaded mods
                Mods.Clear();
                foreach (var m in _allMods) Mods.Add(m);
                return;
            }

            if (string.IsNullOrEmpty(_currentAppId))
            {
                System.Windows.MessageBox.Show("Please select a game before searching mods.", "Error", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            _modSearchTerm = phrase;
            _modSearchPage = 1;
            await SearchWorkshopApiAsync(_modSearchTerm, _modSearchPage, _modSearchPerPage).ConfigureAwait(false);
        }

        private void GameSearchTextBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
        {
            // debounce typing
            _searchDebounceCts?.Cancel();
            _searchDebounceCts = new CancellationTokenSource();
            var token = _searchDebounceCts.Token;

            // TextChanged runs on UI thread, use sender directly
            var textBox = sender as System.Windows.Controls.TextBox;
            var term = textBox?.Text?.Trim();
            if (string.IsNullOrEmpty(term))
            {
                Dispatcher.Invoke(() =>
                {
                    GameSearchResultsList.Visibility = Visibility.Collapsed;
                    _searchResults.Clear();
                });
                return;
            }

            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(400, token).ConfigureAwait(false); // debounce 400ms
                    if (token.IsCancellationRequested) return;
                    await SearchStoreAsync(term).ConfigureAwait(false);
                }
                catch (OperationCanceledException) { }
                catch (Exception ex) { Logger.Log($"Search debounce failed: {ex.Message}"); }
            });
        }

        private async void OnGameSearch_Click(object sender, RoutedEventArgs e)
        {
            var term = GameSearchTextBox.Text?.Trim();
            if (string.IsNullOrEmpty(term)) return;
            StatusTextBlock.Text = "Searching...";
            Logger.Log($"Searching store for: {term}");
            await SearchStoreAsync(term);
        }

        private async Task SearchStoreAsync(string term)
        {
            try
            {
                var url = $"https://store.steampowered.com/api/storesearch/?term={WebUtility.UrlEncode(term)}&l=english&cc=US";
                var txt = await _http.GetStringAsync(url).ConfigureAwait(false);
                using var doc = JsonDocument.Parse(txt);
                var root = doc.RootElement;
                if (root.TryGetProperty("items", out var items))
                {
                    // UI updates must be dispatched
                    Dispatcher.Invoke(() =>
                    {
                        _searchResults.Clear();
                        GameSearchResultsList.Visibility = Visibility.Visible;
                    });

                    foreach (var it in items.EnumerateArray())
                    {
                        var name = it.GetProperty("name").GetString() ?? string.Empty;
                        var id = it.GetProperty("id").GetInt32();
                        var img = it.TryGetProperty("tiny_image", out var ti) ? ti.GetString() ?? string.Empty : string.Empty;

                        var sr = new SearchResult { Name = name, AppId = id, HeaderImage = img };

                        // add to ObservableCollection on UI thread
                        Dispatcher.Invoke(() => _searchResults.Add(sr));
                    }

                    Dispatcher.Invoke(() => StatusTextBlock.Text = $"Found {_searchResults.Count} results");
                    Logger.Log($"Store search returned {_searchResults.Count} results for '{term}'");
                }
                else
                {
                    Dispatcher.Invoke(() =>
                    {
                        _searchResults.Clear();
                        GameSearchResultsList.Visibility = Visibility.Collapsed;
                        StatusTextBlock.Text = "No results";
                    });
                    Logger.Log("Store search returned no items");
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"Store search failed: {ex.Message}");
                Dispatcher.Invoke(() => StatusTextBlock.Text = "Search failed");
            }
        }

        private void GameSearchResultsList_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            if (GameSearchResultsList.SelectedItem is SearchResult sel)
            {
                _currentAppId = sel.AppId.ToString();
                _selectedGameName = sel.Name;
                Logger.Log($"Selected game {sel.Name} ({sel.AppId})");
                GameSearchResultsList.Visibility = Visibility.Collapsed;
            }
        }

        private async Task EnsureSteamCmdAsync()
        {
            try
            {
                Logger.Log("Checking SteamCMD...");
                // if already set and exists, nothing to do
                if (!string.IsNullOrEmpty(_settings.SteamCmdPath) && File.Exists(_settings.SteamCmdPath))
                {
                    Logger.Log($"SteamCMD found at configured path: {_settings.SteamCmdPath}");
                    return;
                }

                // check default appdata location
                var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                var targetDir = Path.Combine(appData, "MSWdownloader", "steamcmd");
                var exePath = Path.Combine(targetDir, "steamcmd.exe");

                if (File.Exists(exePath))
                {
                    _settings.SteamCmdPath = exePath;
                    _settings.Save();
                    Logger.Log($"Found SteamCMD at {exePath}");
                    return;
                }

                // need to download
                Logger.Log("SteamCMD not found. Downloading...");
                var steamCmdUrl = "https://steamcdn-a.akamaihd.net/client/installer/steamcmd.zip";
                Directory.CreateDirectory(targetDir);
                var zipPath = Path.Combine(targetDir, "steamcmd.zip");

                using (var resp = await _http.GetAsync(steamCmdUrl, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false))
                {
                    resp.EnsureSuccessStatusCode();
                    using var fs = File.Create(zipPath);
                    await resp.Content.CopyToAsync(fs).ConfigureAwait(false);
                }

                Logger.Log("Extracting SteamCMD...");
                try
                {
                    ZipFile.ExtractToDirectory(zipPath, targetDir, true);
                }
                catch (Exception ex)
                {
                    Logger.Log($"Failed to extract SteamCMD: {ex.Message}");
                }

                if (File.Exists(exePath))
                {
                    _settings.SteamCmdPath = exePath;
                    _settings.Save();
                    Logger.Log($"SteamCMD ready at {exePath}");
                }
                else
                {
                    Logger.Log("SteamCMD extraction completed but steamcmd.exe not found.");
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"EnsureSteamCmd failed: {ex.Message}");
            }
        }

        private async void FetchMods_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(_currentAppId))
            {
                System.Windows.MessageBox.Show("Please select a game before fetching mods.", "Error", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            _currentPage = 1;
            Mods.Clear();
            _allMods.Clear();
            await LoadPageAsync(_currentPage);
        }

        private async void LoadMore_Click(object sender, RoutedEventArgs e)
        {
            if (!string.IsNullOrEmpty(_modSearchTerm))
            {
                _modSearchPage++;
                await SearchWorkshopApiAsync(_modSearchTerm, _modSearchPage, _modSearchPerPage).ConfigureAwait(false);
            }
            else
            {
                _currentPage++;
                await LoadPageAsync(_currentPage);
            }
        }

        private async Task LoadPageAsync(int page)
        {
            StatusTextBlock.Text = $"Fetching page {page}...";
            Logger.Log($"Fetching page {page} for app {_currentAppId}...");

            ModItem[] items = Array.Empty<ModItem>();
            try
            {
                items = await Task.Run(async () => await FetchWorkshopPageAsync(_currentAppId, page, _numPerPage)).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Dispatcher.Invoke(() =>
                {
                    StatusTextBlock.Text = "Fetch failed";
                });
                Logger.Log($"Fetch failed: {ex.Message}");
                return;
            }

            Dispatcher.Invoke(() =>
            {
                if (items == null || items.Length == 0)
                {
                    StatusTextBlock.Text = "No more items";
                    Logger.Log($"No more items on page {page}.");
                    return;
                }

                foreach (var m in items)
                {
                    // check local metadata
                    if (_settings.AppFolders.TryGetValue(_currentAppId, out var folder))
                    {
                        var meta = Path.Combine(folder, "mods_meta.txt");
                        if (File.Exists(meta))
                        {
                            var lines = File.ReadAllLines(meta);
                            var entry = lines.FirstOrDefault(l => l.StartsWith(m.WorkshopId + ":"));
                            if (!string.IsNullOrEmpty(entry))
                            {
                                m.LocalVersion = entry.Split(':')[1];
                                m.State = m.LocalVersion != m.Version ? DownloadState.UpdateAvailable : DownloadState.Downloaded;
                            }
                        }
                    }

                    Mods.Add(m);
                }

                StatusTextBlock.Text = $"Loaded page {page} ({items.Length} items)";
                Logger.Log($"Loaded page {page} ({items.Length} items)");
            });
        }

        // Fetch a given workshop browse page and enrich items via GetPublishedFileDetails
        private async Task<ModItem[]> FetchWorkshopPageAsync(string appid, int page, int perPage, string? searchTerm = null)
        {
            var browseUrl = $"https://steamcommunity.com/workshop/browse/?appid={appid}&p={page}&numperpage={perPage}";
            if (!string.IsNullOrEmpty(searchTerm))
            {
                browseUrl += "&searchtext=" + WebUtility.UrlEncode(searchTerm);
            }
            string html;
            try
            {
                html = await _http.GetStringAsync(browseUrl).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Logger.Log($"Failed to download browse page: {ex.Message}");
                return Array.Empty<ModItem>();
            }

            var list = new List<ModItem>();
            try
            {
                var doc = new HtmlAgilityPack.HtmlDocument();
                doc.LoadHtml(html);
                var nodes = doc.DocumentNode.SelectNodes("//div[contains(@class,'workshopItem')]");
                if (nodes != null)
                {
                    foreach (var node in nodes)
                    {
                        try
                        {
                            var aUgc = node.SelectSingleNode(".//a[contains(@class,'ugc') and @data-publishedfileid]");
                            var id = aUgc?.GetAttributeValue("data-publishedfileid", null) ?? string.Empty;
                            var imgNode = node.SelectSingleNode(".//img[contains(@class,'workshopItemPreviewImage')]");
                            var img = imgNode?.GetAttributeValue("src", string.Empty) ?? string.Empty;
                            var titleNode = node.SelectSingleNode(".//div[contains(@class,'workshopItemTitle')]");
                            var title = titleNode?.InnerText?.Trim() ?? string.Empty;
                            var authorNode = node.SelectSingleNode(".//div[contains(@class,'workshopItemAuthorName')]/a");
                            var author = authorNode?.InnerText?.Trim() ?? string.Empty;

                            if (!string.IsNullOrEmpty(id))
                            {
                                list.Add(new ModItem { Name = title, Author = author, WorkshopId = id, ThumbnailUrl = img, Version = "", State = DownloadState.NotDownloaded });
                            }
                        }
                        catch (Exception ex)
                        {
                            Logger.Log($"Parse node exception: {ex.Message}");
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"HTML parse failed: {ex.Message}");
            }

            // Now get details via GetPublishedFileDetails in batches
            var ids = list.Select(i => i.WorkshopId).ToArray();
            if (ids.Length > 0)
            {
                var details = await GetPublishedFileDetailsAsync(ids).ConfigureAwait(false);
                foreach (var m in list)
                {
                    if (details.TryGetValue(m.WorkshopId, out var info))
                    {
                        m.Version = info.updated;
                        m.LastUpdated = info.updated;
                        if (!string.IsNullOrEmpty(info.preview_url)) m.ThumbnailUrl = info.preview_url;
                    }
                    else
                    {
                        m.Version = DateTime.UtcNow.ToString("o");
                        m.LastUpdated = m.Version;
                    }
                }
            }

            return list.ToArray();
        }

        // Call Steam Web API: ISteamRemoteStorage/GetPublishedFileDetails/v1
        private async Task<Dictionary<string, (string title, string updated, string preview_url)>> GetPublishedFileDetailsAsync(string[] ids)
        {
            var result = new Dictionary<string, (string, string, string)>();
            try
            {
                var url = "https://api.steampowered.com/ISteamRemoteStorage/GetPublishedFileDetails/v1/";
                var form = new MultipartFormDataContent();
                form.Add(new StringContent(ids.Length.ToString()), "itemcount");
                for (int i = 0; i < ids.Length; i++) form.Add(new StringContent(ids[i]), $"publishedfileids[{i}]");

                var resp = await _http.PostAsync(url, form).ConfigureAwait(false);
                resp.EnsureSuccessStatusCode();
                var json = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);

                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                if (root.TryGetProperty("response", out var respEl) && respEl.TryGetProperty("publishedfiledetails", out var details))
                {
                    foreach (var item in details.EnumerateArray())
                    {
                        var id = item.GetProperty("publishedfileid").GetString() ?? string.Empty;
                        var title = item.GetProperty("title").GetString() ?? string.Empty;
                        var updatedTs = item.TryGetProperty("time_updated", out var t) ? t.GetInt64().ToString() : string.Empty;
                        var preview = item.TryGetProperty("preview_url", out var p) ? p.GetString() ?? string.Empty : string.Empty;

                        string updated = string.Empty;
                        if (long.TryParse(updatedTs, out var uts))
                        {
                            var dt = DateTimeOffset.FromUnixTimeSeconds(uts).UtcDateTime;
                            updated = dt.ToString("o");
                        }

                        if (!string.IsNullOrEmpty(id)) result[id] = (title, updated, preview);
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"Details fetch failed: {ex.Message}");
            }

            return result;
        }

        private string StripHtml(string s) => Regex.Replace(s ?? string.Empty, "<.*?>", string.Empty);

        private void EnqueueDownload(ModItem mod)
        {
            var job = new DownloadJob(mod);
            _downloadJobs.Add(job);
            _downloadQueue.Enqueue(job);
            Logger.Log($"Enqueued download: {mod.Name} ({mod.WorkshopId})");
            if (!_isDownloading) _ = ProcessQueueAsync();
        }

        private async Task ProcessQueueAsync()
        {
            _isDownloading = true;
            while (_downloadQueue.Count > 0)
            {
                var job = _downloadQueue.Dequeue();
                job.IsRunning = true;
                Logger.Log($"Processing queue item: {job.Mod.Name}");
                var appid = _currentAppId;
                _settings.AppFolders.TryGetValue(appid ?? "", out var gameFolder);

                Dispatcher.Invoke(() =>
                {
                    job.Mod.State = DownloadState.Downloading;
                    job.Mod.Progress = 0;
                });

                var ok = await DownloadModWithProgressAsync(job.Mod, gameFolder, job.Cts.Token).ConfigureAwait(false);

                job.IsRunning = false;

                Dispatcher.Invoke(() =>
                {
                    if (ok)
                    {
                        job.Mod.State = DownloadState.Downloaded;
                        job.Mod.Progress = 100;
                        SaveLocalMeta(_currentAppId, job.Mod);
                        Logger.Log($"Downloaded {job.Mod.Name}");
                    }
                    else
                    {
                        job.Mod.State = DownloadState.NotDownloaded;
                        job.Mod.Progress = 0;
                        Logger.Log($"Failed {job.Mod.Name}");
                    }

                    // remove job from observable queue UI
                    _downloadJobs.Remove(job);
                });
            }
            _isDownloading = false;
        }

        private void CopyDirectory(string sourceDir, string destDir)
        {
            try
            {
                foreach (var dirPath in Directory.GetDirectories(sourceDir, "*", SearchOption.AllDirectories))
                {
                    Directory.CreateDirectory(dirPath.Replace(sourceDir, destDir));
                }
                foreach (var newPath in Directory.GetFiles(sourceDir, "*.*", SearchOption.AllDirectories))
                {
                    var destPath = newPath.Replace(sourceDir, destDir);
                    File.Copy(newPath, destPath, true);
                }
            }
            catch (Exception ex)
            {
                Logger.Log("CopyDirectory failed: " + ex.Message);
            }
        }

        private async Task<bool> DownloadModWithProgressAsync(ModItem mod, string gameFolder, CancellationToken token)
        {
            // Only use SteamCMD as requested. Run steamcmd and then move downloaded content into the game folder.
            if (string.IsNullOrEmpty(_settings.SteamCmdPath) || !File.Exists(_settings.SteamCmdPath))
            {
                Logger.Log("SteamCMD path is not set or file does not exist.");
                return false;
            }

            try
            {
                // Set up a working directory where SteamCMD will write steamapps. We create a temporary copy
                // of the SteamCMD installation inside the user's chosen folder so steamcmd writes there.
                string workingDir;
                string tempCmdDir = null;
                if (!string.IsNullOrEmpty(gameFolder))
                {
                    // create a temp steamcmd folder inside the chosen game folder
                    tempCmdDir = Path.Combine(gameFolder, "_steamcmd_temp");
                    try
                    {
                        if (Directory.Exists(tempCmdDir))
                        {
                            // try to remove leftover from previous runs if empty
                            try { Directory.Delete(tempCmdDir, true); } catch { }
                        }
                        Directory.CreateDirectory(tempCmdDir);

                        var originalCmdDir = Path.GetDirectoryName(_settings.SteamCmdPath) ?? string.Empty;
                        if (!string.IsNullOrEmpty(originalCmdDir) && Directory.Exists(originalCmdDir))
                        {
                            CopyDirectory(originalCmdDir, tempCmdDir);
                            Logger.Log($"Copied SteamCMD files to temporary folder {tempCmdDir}");
                        }
                        else
                        {
                            Logger.Log($"Original SteamCMD folder not found: {originalCmdDir}");
                        }

                        workingDir = tempCmdDir;
                    }
                    catch (Exception ex)
                    {
                        Logger.Log($"Failed to prepare temporary SteamCMD folder: {ex.Message}");
                        // fallback to original steamcmd dir
                        workingDir = Path.GetDirectoryName(_settings.SteamCmdPath) ?? Environment.CurrentDirectory;
                    }
                }
                else
                {
                    workingDir = Path.GetDirectoryName(_settings.SteamCmdPath) ?? Environment.CurrentDirectory;
                }

                var psi = new ProcessStartInfo(_settings.SteamCmdPath, $" +login anonymous +workshop_download_item {_currentAppId} {mod.WorkshopId} +quit")
                {
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    WorkingDirectory = workingDir
                };

                using var p = new Process();
                p.StartInfo = psi;
                p.EnableRaisingEvents = true;

                var outputSb = new StringBuilder();
                var errorSb = new StringBuilder();

                p.OutputDataReceived += (s, e) => { if (e.Data != null) { Logger.Log(e.Data); outputSb.AppendLine(e.Data); } };
                p.ErrorDataReceived += (s, e) => { if (e.Data != null) { Logger.Log(e.Data); errorSb.AppendLine(e.Data); } };

                if (!p.Start())
                {
                    Logger.Log("Failed to start SteamCMD process.");
                    return false;
                }

                p.BeginOutputReadLine();
                p.BeginErrorReadLine();

                var tcs = new TaskCompletionSource<int>();
                p.Exited += (s, e) => tcs.TrySetResult(p.ExitCode);

                using var reg = token.Register(() =>
                {
                    try { if (!p.HasExited) p.Kill(); } catch { }
                });

                // approximate progress while running
                var progressTask = Task.Run(async () =>
                {
                    while (!p.HasExited)
                    {
                        if (token.IsCancellationRequested) break;
                        Dispatcher.Invoke(() => mod.Progress = Math.Min(mod.Progress + 5, 95));
                        await Task.Delay(1000);
                    }
                });

                var exitCode = await tcs.Task.ConfigureAwait(false);
                await progressTask.ConfigureAwait(false);

                if (token.IsCancellationRequested)
                {
                    Logger.Log($"SteamCMD download cancelled for {mod.WorkshopId}");
                    return false;
                }

                if (exitCode != 0)
                {
                    Logger.Log($"SteamCMD failed for {mod.WorkshopId}: {errorSb}");
                    return false;
                }

                Logger.Log($"SteamCMD finished for {mod.WorkshopId}");

                // SteamCMD places workshop files under the working directory's steamapps/workshop/content/<appid>/<id>
                var steamWorkshopPath = Path.Combine(workingDir, "steamapps", "workshop", "content", _currentAppId, mod.WorkshopId);

                if (!string.IsNullOrEmpty(gameFolder) && Directory.Exists(steamWorkshopPath))
                {
                    // Destination for the mod folder directly inside the chosen folder
                    var destFolder = Path.Combine(gameFolder, mod.WorkshopId);
                    try
                    {
                        // remove existing target if present
                        if (Directory.Exists(destFolder)) Directory.Delete(destFolder, true);

                        // Move downloaded folder into target location
                        Directory.Move(steamWorkshopPath, destFolder);
                        Logger.Log($"Moved downloaded mod folder to {destFolder}");

                        // attempt cleanup of steamapps tree inside the temp steamcmd dir (if used)
                        try
                        {
                            if (!string.IsNullOrEmpty(tempCmdDir) && Directory.Exists(tempCmdDir))
                            {
                                // remove steamapps if empty
                                var steamapps = Path.Combine(tempCmdDir, "steamapps");
                                if (Directory.Exists(steamapps) && !Directory.EnumerateFileSystemEntries(steamapps).Any())
                                {
                                    Directory.Delete(steamapps, true);
                                }

                                // try to delete the temp folder root if now empty
                                if (!Directory.EnumerateFileSystemEntries(tempCmdDir).Any())
                                {
                                    Directory.Delete(tempCmdDir, true);
                                    Logger.Log($"Deleted temporary SteamCMD folder {tempCmdDir}");
                                }
                            }
                        }
                        catch (Exception ex)
                        {
                            Logger.Log($"Cleanup of temporary SteamCMD folder failed: {ex.Message}");
                        }
                    }
                    catch (Exception ex)
                    {
                        Logger.Log($"Failed to move downloaded folder to target location: {ex.Message}");
                        // fallback: copy
                        try
                        {
                            if (!Directory.Exists(destFolder)) Directory.CreateDirectory(destFolder);
                            CopyDirectory(steamWorkshopPath, destFolder);
                            Logger.Log($"Copied downloaded files to {destFolder} as fallback");

                            try { Directory.Delete(steamWorkshopPath, true); } catch { }
                        }
                        catch (Exception cex)
                        {
                            Logger.Log($"Fallback copy failed: {cex.Message}");
                        }
                    }
                }
                else
                {
                    Logger.Log($"SteamCMD download completed, but could not find downloaded files at {steamWorkshopPath}.");
                }

                // ensure temporary steamcmd cleanup if download failed or folder still exists
                try
                {
                    if (!string.IsNullOrEmpty(tempCmdDir) && Directory.Exists(tempCmdDir))
                    {
                        // remove temp folder if empty
                        if (!Directory.EnumerateFileSystemEntries(tempCmdDir).Any())
                        {
                            Directory.Delete(tempCmdDir, true);
                            Logger.Log($"Deleted temporary SteamCMD folder {tempCmdDir}");
                        }
                    }
                }
                catch { }

                return true;
            }
            catch (OperationCanceledException)
            {
                Logger.Log($"Download cancelled: {mod.WorkshopId}");
                return false;
            }
            catch (Exception ex)
            {
                Logger.Log($"SteamCMD error: {ex.Message}");
                return false;
            }
        }

        private async void OnDownloadButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is System.Windows.Controls.Button b && b.Tag is ModItem mod)
            {
                if (mod.State == DownloadState.Downloading) return;
                EnqueueDownload(mod);
            }
        }

        private void CancelQueueItem_Click(object sender, RoutedEventArgs e)
        {
            if (sender is System.Windows.Controls.Button b && b.Tag is DownloadJob job)
            {
                // cancel the job
                job.Cancel();

                // if job is still queued, remove it
                if (!job.IsRunning)
                {
                    // remove from queue
                    var items = _downloadQueue.ToList();
                    var remaining = items.Where(x => x != job).ToList();
                    _downloadQueue = new Queue<DownloadJob>(remaining);

                    // remove from UI list
                    _downloadJobs.Remove(job);
                    Logger.Log($"Cancelled queued item: {job.Mod.Name}");
                }
                else
                {
                    Logger.Log($"Cancelling running item: {job.Mod.Name}");
                }
            }
        }

        private void OpenLogWindow_Click(object sender, RoutedEventArgs e)
        {
            if (_logWindow == null || !_logWindow.IsVisible)
            {
                _logWindow = new LogWindow();
                _logWindow.Show();
            }
            else
            {
                _logWindow.Activate();
            }
        }

        private void SaveLocalMeta(string appid, ModItem mod)
        {
            if (string.IsNullOrEmpty(appid)) return;
            if (!_settings.AppFolders.TryGetValue(appid, out var folder)) return;
            try
            {
                var metaFile = Path.Combine(folder, "mods_meta.txt");
                var lines = new System.Collections.Generic.List<string>();
                if (File.Exists(metaFile)) lines.AddRange(File.ReadAllLines(metaFile));
                lines.RemoveAll(l => l.StartsWith(mod.WorkshopId + ":"));
                var version = string.IsNullOrEmpty(mod.Version) ? DateTime.UtcNow.ToString("o") : mod.Version;
                lines.Add(mod.WorkshopId + ":" + version);
                File.WriteAllLines(metaFile, lines);
                Logger.Log($"Saved local metadata for {mod.WorkshopId}");
            }
            catch (Exception ex)
            {
                Logger.Log($"Failed to save local metadata: {ex.Message}");
            }
        }
    }
}

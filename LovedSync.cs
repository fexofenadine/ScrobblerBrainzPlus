using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Properties = ScrobblerBrainzPlus.Properties;

namespace MusicBeePlugin
{
    //loved track sync with listenbrainz, added by ScrobblerBrainz+
    public partial class Plugin
    {
        public bool syncLovesOnStartup = false;
        public bool sendLoves = false;
        public bool clearLoves = false;

        const string lovedSyncMenuText = "ScrobblerBrainz+: Sync loved tracks";
        const string lovedSyncName = "loved track sync";
        const string noLovesMessage = "this server doesn't keep loved tracks (only ListenBrainz does)";
        const string pendingLovesFileName = "pending-loves.dat";
        const int feedbackPageSize = 1000;
        //how musicbee marks a loved track
        const string loveValue = "L";

        enum LoveResult { Sent, Retry, Rejected }

        //love states this plugin wrote, so the resulting RatingChanged isn't sent back to the server
        readonly Dictionary<string, bool> loveWrites = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        //love states just before a user's change, so a changed love can be told from a changed star rating
        readonly Dictionary<string, bool> loveBefore = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        readonly object loveLock = new object();
        readonly object pendingLovesLock = new object();

        void LoadLovedSettings()
        {
            Properties.Settings s = Properties.Settings.Default;
            syncLovesOnStartup = s.syncLovesOnStartup;
            sendLoves = s.sendLoves;
            clearLoves = s.clearLoves;
        }

        void AddLovedMenus()
        {
            try
            {
                mbApiInterface.MB_AddMenuItem("mnuTools/" + lovedSyncMenuText, null, (sender, e) => StartLovedSync(false));
                mbApiInterface.MB_RegisterCommand(lovedSyncMenuText, (sender, e) => StartLovedSync(false));
            }
            catch
            {
                //older musicbee without menu support, the startup sync still works
            }
        }

        //at startup, after the play count sync: retry loves that couldn't be sent, then sync if that's turned on
        void StartLovedStartup()
        {
            if (String.IsNullOrEmpty(userToken))
            {
                return;
            }
            if (sendLoves)
            {
                string baseUrl = BaseUrl(serverUrl);
                string token = userToken;
                int timeout = requestTimeoutSeconds;
                Task.Run(() =>
                {
                    try
                    {
                        FlushPendingLoves(baseUrl, token, timeout, true);
                    }
                    catch
                    {
                        //they stay queued for next time
                    }
                });
            }
            if (syncLovesOnStartup)
            {
                StartLovedSync(true);
            }
        }

        //waitForOthers queues behind a running sync instead of giving up, for the startup run
        void StartLovedSync(bool waitForOthers)
        {
            if (String.IsNullOrEmpty(userToken))
            {
                SyncStatus("enter a user token in the plugin settings first");
                return;
            }
            if (!waitForOthers && Volatile.Read(ref syncRunning) != 0)
            {
                SyncStatus("a sync is already running");
                return;
            }

            //snapshot the settings so a save mid-sync can't mix them
            string baseUrl = BaseUrl(serverUrl);
            string token = userToken;
            int timeout = requestTimeoutSeconds;
            int duplicates = playCountDuplicates;
            bool clear = clearLoves;
            bool send = sendLoves;

            try
            {
                mbApiInterface.MB_CreateBackgroundTask(() =>
                {
                    while (Interlocked.CompareExchange(ref syncRunning, 1, 0) != 0)
                    {
                        if (!waitForOthers)
                        {
                            SyncStatus("a sync is already running");
                            return;
                        }
                        SyncStatus("waiting for the play count sync...");
                        Thread.Sleep(1000);
                    }
                    try
                    {
                        RunLovedSync(baseUrl, token, timeout, duplicates, clear, send);
                    }
                    catch (Exception ex)
                    {
                        SyncFailed(InnermostMessage(ex), lovedSyncName);
                    }
                    finally
                    {
                        Interlocked.Exchange(ref syncRunning, 0);
                    }
                }, null);
            }
            catch (Exception ex)
            {
                SyncFailed(InnermostMessage(ex), lovedSyncName);
            }
        }

        void RunLovedSync(string baseUrl, string token, int timeout, int duplicates, bool clear, bool send)
        {
            if (KoitoRoot(baseUrl) != null)
            {
                SyncFailed(noLovesMessage, lovedSyncName);
                return;
            }

            ApiClient client = new ApiClient(token, timeout);
            SyncStatus("fetching loved tracks from the server...");
            Stopwatch serverTime = Stopwatch.StartNew();
            //send what's waiting first, so the list below includes it and a clear can't undo it
            HashSet<string> pending = FlushPendingLoves(baseUrl, token, timeout, send);
            int unresolved;
            string error;
            List<ServerTrack> loved = FetchListenBrainzLoves(client, baseUrl, out unresolved, out error);
            if (loved == null)
            {
                SyncFailed(error, lovedSyncName);
                return;
            }
            serverTime.Stop();

            Stopwatch libraryTime = Stopwatch.StartNew();
            Dictionary<string, List<LibraryTrack>> library = IndexLibrary();
            libraryTime.Stop();
            SyncStatus("matching " + loved.Count + " loved tracks with the library...");

            HashSet<string> toLove = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            //every copy of a loved track, so clearing never touches a copy the duplicates setting left out
            HashSet<string> keep = new HashSet<string>(pending, StringComparer.OrdinalIgnoreCase);
            int unmatched = 0;
            int skipped = 0;
            foreach (ServerTrack track in loved)
            {
                List<LibraryTrack> copies = TitleArtistMatches(track, library);
                if (copies == null)
                {
                    unmatched++;
                    continue;
                }
                foreach (LibraryTrack copy in copies)
                {
                    keep.Add(copy.Url);
                }
                bool skip;
                List<LibraryTrack> chosen = MatchLibraryTracks(track, library, duplicates, null, out skip);
                if (chosen == null)
                {
                    skipped++;
                    continue;
                }
                foreach (LibraryTrack copy in chosen)
                {
                    toLove.Add(copy.Url);
                }
            }

            int added = 0;
            int already = 0;
            int failed = 0;
            foreach (string url in toLove)
            {
                if (IsLoved(url))
                {
                    already++;
                }
                else if (WriteLove(url, true))
                {
                    added++;
                }
                else
                {
                    failed++;
                }
            }

            int cleared = 0;
            string clearNote = null;
            if (clear)
            {
                if (loved.Count == 0)
                {
                    clearNote = "nothing cleared as the server has no loved tracks";
                }
                else if (unresolved > 0)
                {
                    clearNote = "nothing cleared as " + unresolved + " loved track" + (unresolved == 1 ? "" : "s")
                                + " on the server couldn't be identified";
                }
                else
                {
                    List<string> files = library.Values.SelectMany(l => l.Select(t => t.Url)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                    for (int i = 0; i < files.Count; i++)
                    {
                        if (i % 5000 == 0)
                        {
                            SyncStatus("checking loves in the library " + i + "/" + files.Count + "...");
                        }
                        if (!keep.Contains(files[i]) && IsLoved(files[i]))
                        {
                            if (WriteLove(files[i], false))
                            {
                                cleared++;
                            }
                            else
                            {
                                failed++;
                            }
                        }
                    }
                }
            }

            if (added + cleared > 0)
            {
                mbApiInterface.MB_RefreshPanels();
            }

            List<string> summary = new List<string> { added + " loved", already + " already loved", unmatched + " not in the library" };
            if (clear && clearNote == null)
            {
                summary.Add(cleared + " cleared");
            }
            if (skipped > 0)
            {
                summary.Add(skipped + " skipped as duplicates");
            }
            if (unresolved > 0)
            {
                summary.Add(unresolved + " couldn't be identified on the server");
            }
            if (clearNote != null)
            {
                summary.Add(clearNote);
            }
            if (failed > 0)
            {
                summary.Add(failed + " couldn't be written");
            }
            SyncStatus("loved tracks: " + String.Join(", ", summary) + Timings(serverTime, libraryTime));
        }

        //the user's loved recordings from listenbrainz, unresolved counts loves the server couldn't give a title and artist for
        List<ServerTrack> FetchListenBrainzLoves(ApiClient client, string baseUrl, out int unresolved, out string error)
        {
            unresolved = 0;
            string user = ListenBrainzUser(client, baseUrl, out error);
            if (user == null)
            {
                return null;
            }

            List<ServerTrack> tracks = new List<ServerTrack>();
            for (int page = 0; page < maxPages; page++)
            {
                int offset = page * feedbackPageSize;
                SyncStatus("fetching loved tracks from the server (" + offset + ")...");
                HttpStatusCode status;
                Dictionary<string, object> response = GetJson(client, baseUrl + "feedback/user/" + Uri.EscapeDataString(user)
                                                                      + "/get-feedback?score=1&metadata=true&count=" + feedbackPageSize
                                                                      + "&offset=" + offset, out status, out error);
                if (status == HttpStatusCode.NotFound)
                {
                    error = noLovesMessage;
                    return null;
                }
                if (response == null)
                {
                    return null;
                }

                List<Dictionary<string, object>> feedback = JsonArray(response, "feedback");
                foreach (Dictionary<string, object> item in feedback)
                {
                    Dictionary<string, object> metadata = JsonObject(item, "track_metadata");
                    ServerTrack track = new ServerTrack
                    {
                        Title = JsonString(metadata, "track_name"),
                        Credit = JsonString(metadata, "artist_name"),
                        Album = JsonString(metadata, "release_name"),
                        Count = 1
                    };
                    if (String.IsNullOrWhiteSpace(track.Title) || String.IsNullOrWhiteSpace(track.Credit))
                    {
                        unresolved++;
                        continue;
                    }
                    foreach (Dictionary<string, object> artist in JsonArray(JsonObject(metadata, "mbid_mapping"), "artists"))
                    {
                        track.Artists.Add(Normalise(JsonString(artist, "artist_credit_name")));
                    }
                    tracks.Add(track);
                }
                if (feedback.Count < feedbackPageSize || offset + feedback.Count >= JsonLong(response, "total_count"))
                {
                    break;
                }
            }
            return tracks;
        }

        bool IsLoved(string url)
        {
            string value = mbApiInterface.Library_GetFileTag(url, MetaDataType.RatingLove);
            return value != null && value.StartsWith(loveValue, StringComparison.OrdinalIgnoreCase);
        }

        //sets or clears the love, committing only if musicbee doesn't apply it straight away
        bool WriteLove(string url, bool loved)
        {
            lock (loveLock)
            {
                loveWrites[url] = loved;
            }
            mbApiInterface.Library_SetFileTag(url, MetaDataType.RatingLove, loved ? loveValue : "");
            if (IsLoved(url) != loved)
            {
                mbApiInterface.Library_CommitTagsToFile(url);
            }
            if (IsLoved(url) == loved)
            {
                return true;
            }
            lock (loveLock)
            {
                loveWrites.Remove(url);
            }
            return false;
        }

        //true when a RatingChanged notification comes from a love this plugin wrote
        bool IsLoveSyncWrite(string url)
        {
            lock (loveLock)
            {
                bool written;
                if (!loveWrites.TryGetValue(url, out written))
                {
                    return false;
                }
                loveWrites.Remove(url);
                return IsLoved(url) == written;
            }
        }

        //called before a rating or love changes, remembers the love so the change can be compared
        void LoveChanging(string url)
        {
            if (!sendLoves || String.IsNullOrEmpty(url))
            {
                return;
            }
            lock (loveLock)
            {
                if (!loveWrites.ContainsKey(url))
                {
                    loveBefore[url] = IsLoved(url);
                }
            }
        }

        //called after a rating or love changed, sends the love to the server when it was the love that changed
        void LoveChanged(string url)
        {
            if (!sendLoves || String.IsNullOrEmpty(url))
            {
                return;
            }
            bool known;
            bool before;
            lock (loveLock)
            {
                known = loveBefore.TryGetValue(url, out before);
                loveBefore.Remove(url);
            }
            if (String.IsNullOrEmpty(userToken) || IsLoveSyncWrite(url))
            {
                return;
            }

            bool now = IsLoved(url);
            //a star rating changed, not the love
            if (known && before == now)
            {
                return;
            }
            //without knowing the old state an unlove could remove a love that only exists on the server
            if (!known && !now)
            {
                return;
            }

            string baseUrl = BaseUrl(serverUrl);
            string token = userToken;
            int timeout = requestTimeoutSeconds;
            int score = now ? 1 : 0;
            Task.Run(() =>
            {
                try
                {
                    PushLove(url, score, baseUrl, token, timeout);
                }
                catch
                {
                    //the love is not sent, the next one will be
                }
            });
        }

        void PushLove(string url, int score, string baseUrl, string token, int timeout)
        {
            if (KoitoRoot(baseUrl) != null)
            {
                return;
            }
            string detail;
            switch (SendLove(url, score, baseUrl, token, timeout, out detail))
            {
                case LoveResult.Retry:
                    AddPendingLove(url, score);
                    break;
                case LoveResult.Rejected:
                    LogLoveProblem(detail);
                    break;
            }
        }

        //sends one love, 1 for loved and 0 to remove it
        LoveResult SendLove(string url, int score, string baseUrl, string token, int timeout, out string detail)
        {
            detail = null;
            string mbid = RecordingMbid(url);
            if (mbid == null)
            {
                //listenbrainz needs a recording id to attach a love to
                return LoveResult.Rejected;
            }
            try
            {
                ApiClient client = new ApiClient(token, timeout);
                using (HttpResponseMessage response = client.PostJson(baseUrl + "feedback/recording-feedback",
                                                                      "{\"recording_mbid\": \"" + mbid + "\", \"score\": " + score + "}"))
                {
                    if (response.IsSuccessStatusCode)
                    {
                        return LoveResult.Sent;
                    }
                    int status = (int)response.StatusCode;
                    detail = "love not sent, the server answered HTTP " + status + " for " + mbid;
                    return status == 401 || status == 403 || status == 408 || status == 429 || status >= 500
                           ? LoveResult.Retry
                           : LoveResult.Rejected;
                }
            }
            catch (Exception ex)
            {
                detail = "love not sent: " + InnermostMessage(ex);
                return LoveResult.Retry;
            }
        }

        //the recording id from the file's tags, null when there isn't a valid one
        static string RecordingMbid(string url)
        {
            try
            {
                using (TagLib.File file = TagLib.File.Create(url))
                {
                    Guid id;
                    return Guid.TryParse(file.Tag.MusicBrainzTrackId, out id) ? id.ToString() : null;
                }
            }
            catch
            {
                return null;
            }
        }

        void LogLoveProblem(string detail)
        {
            if (!errorLog || detail == null)
            {
                return;
            }
            try
            {
                System.IO.File.AppendAllText(DataFolder() + "error.log", DateTime.Now + " " + detail + Environment.NewLine);
            }
            catch
            {
                //logging is best effort
            }
        }

        //loves that couldn't be sent, one per line as the file's path and the score
        List<KeyValuePair<string, int>> ReadPendingLoves()
        {
            List<KeyValuePair<string, int>> items = new List<KeyValuePair<string, int>>();
            try
            {
                foreach (string line in System.IO.File.ReadAllLines(DataFolder() + pendingLovesFileName))
                {
                    int split = line.LastIndexOf('\t');
                    int score;
                    if (split > 0 && int.TryParse(line.Substring(split + 1), out score))
                    {
                        items.Add(new KeyValuePair<string, int>(line.Substring(0, split), score));
                    }
                }
            }
            catch
            {
                //no file means nothing is waiting
            }
            return items;
        }

        void WritePendingLoves(List<KeyValuePair<string, int>> items)
        {
            try
            {
                string path = DataFolder() + pendingLovesFileName;
                if (items.Count == 0)
                {
                    System.IO.File.Delete(path);
                }
                else
                {
                    System.IO.File.WriteAllLines(path, items.Select(i => i.Key.Replace('\t', ' ') + "\t" + i.Value));
                }
            }
            catch
            {
                //the queue is best effort
            }
        }

        void AddPendingLove(string url, int score)
        {
            lock (pendingLovesLock)
            {
                List<KeyValuePair<string, int>> items = ReadPendingLoves();
                items.RemoveAll(i => String.Equals(i.Key, url, StringComparison.OrdinalIgnoreCase));
                items.Add(new KeyValuePair<string, int>(url, score));
                WritePendingLoves(items);
            }
        }

        //sends the queued loves when send is on, returns the files still waiting
        HashSet<string> FlushPendingLoves(string baseUrl, string token, int timeout, bool send)
        {
            lock (pendingLovesLock)
            {
                List<KeyValuePair<string, int>> items = ReadPendingLoves();
                if (items.Count == 0)
                {
                    return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                }
                if (send && KoitoRoot(baseUrl) == null)
                {
                    List<KeyValuePair<string, int>> left = new List<KeyValuePair<string, int>>();
                    for (int i = 0; i < items.Count; i++)
                    {
                        string detail;
                        LoveResult result = SendLove(items[i].Key, items[i].Value, baseUrl, token, timeout, out detail);
                        if (result == LoveResult.Retry)
                        {
                            //the server is unreachable or unhappy, so keep this and the rest for next time
                            left.AddRange(items.Skip(i));
                            break;
                        }
                        if (result == LoveResult.Rejected)
                        {
                            LogLoveProblem(detail);
                        }
                    }
                    WritePendingLoves(left);
                    items = left;
                }
                return new HashSet<string>(items.Select(i => i.Key), StringComparer.OrdinalIgnoreCase);
            }
        }
    }
}

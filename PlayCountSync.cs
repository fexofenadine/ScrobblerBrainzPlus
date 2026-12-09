using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using Properties = ScrobblerBrainzPlus.Properties;

namespace MusicBeePlugin
{
    //play count sync from listenbrainz or koito into the musicbee library, added by ScrobblerBrainz+
    public partial class Plugin
    {
        public const int syncModeRaise = 0;
        public const int syncModeMirror = 1;
        public const int duplicatesFirst = 0;
        public const int duplicatesAll = 1;
        public const int duplicatesSkip = 2;

        public bool syncPlayCountsOnStartup = false;
        public int playCountSyncMode = syncModeRaise;
        public int playCountDuplicates = duplicatesFirst;

        const string syncMenuText = "ScrobblerBrainz+: Sync play counts";
        const string selectedSyncMenuText = "ScrobblerBrainz+: Sync play counts of selected tracks";
        const string fullSyncMenuText = "ScrobblerBrainz+: Full play count resync";
        const int listenBrainzPageSize = 1000;
        const int koitoPageSize = 500;
        const int maxPages = 1000;

        //cached library index and last sync times, in the plugin's data folder
        const string indexFileName = "library-index.dat";
        const string indexHeader = "ScrobblerBrainzPlus library index 1";
        const string stateFileName = "sync-state.dat";

        //incremental koito sync looks back this far before the last sync, totals are absolute so overlap is harmless
        const int syncOverlapSeconds = 600;
        //beyond this many changed tracks one full fetch is quicker than a request per track
        const int incrementalTrackLimit = 300;
        //beyond this many selected titles one full fetch is quicker than a search per title
        const int selectedSearchLimit = 100;
        //koito's search keeps only its best 8 of the first 50 partial matches
        const int koitoSearchResultCap = 8;

        const string unsupportedServerMessage = "this server doesn't provide play counts (only ListenBrainz and Koito are supported)";
        const string rejectedTokenMessage = "the server rejected the token";

        static int syncRunning = 0;

        //play counts this plugin wrote, so the resulting PlayCountersChanged isn't scrobbled
        readonly Dictionary<string, int> syncWrites = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        readonly object syncWritesLock = new object();

        class ServerTrack
        {
            public string Title;
            public string Credit;
            string normalisedCredit;

            //normalised once, it's compared against every candidate file
            public string NormalisedCredit
            {
                get { return normalisedCredit ?? (normalisedCredit = Normalise(Credit)); }
            }
            public List<string> Artists = new List<string>();
            public string Album;
            public long AlbumId;
            public long Count;
        }

        class LibraryTrack
        {
            public string Url;
            public string Title;
            public string Artist;
            public HashSet<string> Artists;
            public string Album;
        }

        void LoadPlayCountSettings()
        {
            Properties.Settings s = Properties.Settings.Default;
            syncPlayCountsOnStartup = s.syncPlayCountsOnStartup;
            playCountSyncMode = Clamp(s.playCountSyncMode, syncModeRaise, syncModeMirror);
            playCountDuplicates = Clamp(s.playCountDuplicates, duplicatesFirst, duplicatesSkip);
        }

        void AddPlayCountMenus()
        {
            try
            {
                //tools has the library-wide syncs, the track context menu the selected and recent ones
                mbApiInterface.MB_AddMenuItem("mnuTools/" + syncMenuText, null, (sender, e) => StartPlayCountSync(null, false));
                mbApiInterface.MB_AddMenuItem("mnuTools/" + fullSyncMenuText, null, (sender, e) => StartPlayCountSync(null, true));
                mbApiInterface.MB_AddMenuItem("context.Main/" + selectedSyncMenuText, null, (sender, e) => SyncSelectedPlayCounts());
                mbApiInterface.MB_AddMenuItem("context.Main/" + syncMenuText, null, (sender, e) => StartPlayCountSync(null, false));
                mbApiInterface.MB_RegisterCommand(syncMenuText, (sender, e) => StartPlayCountSync(null, false));
                mbApiInterface.MB_RegisterCommand(selectedSyncMenuText, (sender, e) => SyncSelectedPlayCounts());
                mbApiInterface.MB_RegisterCommand(fullSyncMenuText, (sender, e) => StartPlayCountSync(null, true));
            }
            catch
            {
                //older musicbee without menu support, startup sync still works
            }
        }

        void SyncSelectedPlayCounts()
        {
            string[] selected;
            if (!mbApiInterface.Library_QueryFilesEx("domain=SelectedFiles", out selected) || selected == null || selected.Length == 0)
            {
                SyncStatus("no tracks selected");
                return;
            }
            StartPlayCountSync(selected, false);
        }

        //onlyFiles null syncs the whole library, full ignores the last sync time and fetches every count
        void StartPlayCountSync(string[] onlyFiles, bool full)
        {
            if (String.IsNullOrEmpty(userToken))
            {
                SyncStatus("enter a user token in the plugin settings first");
                return;
            }
            if (Interlocked.CompareExchange(ref syncRunning, 1, 0) != 0)
            {
                SyncStatus("play count sync is already running");
                return;
            }

            //snapshot the settings so a save mid-sync can't mix them
            string baseUrl = BaseUrl(serverUrl);
            string token = userToken;
            int timeout = requestTimeoutSeconds;
            int mode = playCountSyncMode;
            int duplicates = playCountDuplicates;

            try
            {
                mbApiInterface.MB_CreateBackgroundTask(() =>
                {
                    try
                    {
                        RunPlayCountSync(baseUrl, token, timeout, mode, duplicates, onlyFiles, full);
                    }
                    catch (Exception ex)
                    {
                        SyncFailed(InnermostMessage(ex));
                    }
                    finally
                    {
                        Interlocked.Exchange(ref syncRunning, 0);
                    }
                }, null);
            }
            catch (Exception ex)
            {
                Interlocked.Exchange(ref syncRunning, 0);
                SyncFailed(InnermostMessage(ex));
            }
        }

        void RunPlayCountSync(string baseUrl, string token, int timeout, int mode, int duplicates, string[] onlyFiles, bool full)
        {
            SyncStatus("fetching play counts from the server...");
            Stopwatch serverTime = Stopwatch.StartNew();
            long syncStart = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            long lastSync = full ? 0 : ReadLastSync(baseUrl);
            List<ServerTrack> serverTracks = null;
            bool incremental = false;
            string error = null;
            ApiClient client = new ApiClient(token, timeout);

            string koitoRoot = KoitoRoot(baseUrl);
            HashSet<string> selectedTitles = null;
            if (onlyFiles != null)
            {
                //selected tracks are looked up by title instead of fetching every count
                List<string> rawTitles = RawTitles(onlyFiles);
                selectedTitles = new HashSet<string>(rawTitles.Select(Normalise));
                if (koitoRoot != null && rawTitles.Count <= selectedSearchLimit)
                {
                    serverTracks = FetchKoitoForTitles(client, koitoRoot, rawTitles, out error);
                    if (serverTracks == null)
                    {
                        SyncFailed(error);
                        return;
                    }
                }
            }
            else if (koitoRoot != null && lastSync > 0)
            {
                bool tooMany;
                serverTracks = FetchKoitoChanges(client, koitoRoot, lastSync - syncOverlapSeconds, out tooMany, out error);
                incremental = serverTracks != null;
                if (serverTracks == null && !tooMany)
                {
                    SyncFailed(error);
                    return;
                }
            }
            if (serverTracks == null)
            {
                serverTracks = koitoRoot != null
                               ? FetchKoitoPlayCounts(client, koitoRoot, out error)
                               : FetchListenBrainzPlayCounts(client, baseUrl, out error);
            }
            if (serverTracks == null)
            {
                SyncFailed(error);
                return;
            }
            serverTime.Stop();

            if (selectedTitles != null)
            {
                serverTracks = serverTracks.Where(t => selectedTitles.Contains(Normalise(t.Title))).ToList();
            }

            if (incremental && serverTracks.Count == 0)
            {
                WriteLastSync(baseUrl, syncStart);
                SyncStatus("no new listens since the last sync" + Timings(serverTime, null));
                return;
            }

            Stopwatch libraryTime = Stopwatch.StartNew();
            Dictionary<string, List<LibraryTrack>> library = IndexLibrary();
            libraryTime.Stop();
            SyncStatus("matching " + serverTracks.Count + " tracks with the library...");
            Dictionary<long, string> koitoAlbums = new Dictionary<long, string>();

            //total plays per library file, several server entries can land on one file
            Dictionary<string, long> totals = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            int unmatched = 0;
            int ambiguous = 0;
            foreach (ServerTrack serverTrack in serverTracks)
            {
                bool skipped;
                List<LibraryTrack> candidates = MatchLibraryTracks(serverTrack, library, duplicates,
                                                                   st => st.AlbumId > 0 && koitoRoot != null
                                                                         ? KoitoAlbumTitle(client, koitoRoot, st.AlbumId, koitoAlbums)
                                                                         : null,
                                                                   out skipped);
                if (candidates == null)
                {
                    if (skipped)
                    {
                        ambiguous++;
                    }
                    else
                    {
                        unmatched++;
                    }
                    continue;
                }

                foreach (LibraryTrack candidate in candidates)
                {
                    long total;
                    totals.TryGetValue(candidate.Url, out total);
                    totals[candidate.Url] = total + serverTrack.Count;
                }
            }

            IEnumerable<string> targets = totals.Keys;
            int notOnServer = 0;
            if (onlyFiles != null)
            {
                targets = onlyFiles.Where(f => totals.ContainsKey(f)).ToList();
                notOnServer = onlyFiles.Length - targets.Count();
            }

            int updated = 0;
            int unchanged = 0;
            int failed = 0;
            int done = 0;
            List<string> targetList = targets.ToList();
            foreach (string url in targetList)
            {
                if (++done % 200 == 0)
                {
                    SyncStatus("updating play counts " + done + "/" + targetList.Count + "...");
                }
                int serverCount = (int)Math.Min(int.MaxValue, totals[url]);
                int current = ReadPlayCount(url);
                bool change = mode == syncModeMirror ? serverCount != current : serverCount > current;
                if (!change)
                {
                    unchanged++;
                }
                else if (WritePlayCount(url, serverCount))
                {
                    updated++;
                }
                else
                {
                    failed++;
                }
            }

            if (updated > 0)
            {
                mbApiInterface.MB_RefreshPanels();
            }

            if (onlyFiles == null)
            {
                WriteLastSync(baseUrl, syncStart);
            }

            List<string> summary = new List<string> { updated + " play count" + (updated == 1 ? "" : "s") + " updated" };
            summary.Add(unchanged + " unchanged");
            if (onlyFiles != null)
            {
                summary[0] = onlyFiles.Length + " selected track" + (onlyFiles.Length == 1 ? "" : "s") + ": " + summary[0];
                summary.Add(notOnServer + " not on the server");
            }
            else
            {
                summary.Add(unmatched + (incremental ? " recently played tracks" : " server tracks") + " not in the library");
            }
            if (ambiguous > 0)
            {
                summary.Add(ambiguous + " skipped as duplicates");
            }
            if (failed > 0)
            {
                summary.Add(failed + " couldn't be written");
            }
            SyncStatus(String.Join(", ", summary) + Timings(serverTime, libraryTime));
        }

        //every library file with the server track's title and artist, null when there is none
        List<LibraryTrack> TitleArtistMatches(ServerTrack serverTrack, Dictionary<string, List<LibraryTrack>> library)
        {
            List<LibraryTrack> candidates;
            if (!library.TryGetValue(Normalise(serverTrack.Title), out candidates))
            {
                return null;
            }
            candidates = candidates.Where(c => ArtistMatches(c, serverTrack)).ToList();
            return candidates.Count == 0 ? null : candidates;
        }

        //library files for a server track, same title and artist, narrowed by album and then by the duplicates setting
        //null when nothing matches, or when several do and duplicates says to skip them, which sets skipped
        List<LibraryTrack> MatchLibraryTracks(ServerTrack serverTrack, Dictionary<string, List<LibraryTrack>> library, int duplicates,
                                              Func<ServerTrack, string> lookupAlbum, out bool skipped)
        {
            skipped = false;
            List<LibraryTrack> candidates = TitleArtistMatches(serverTrack, library);
            if (candidates == null)
            {
                return null;
            }

            if (candidates.Count > 1)
            {
                if (serverTrack.Album == null && lookupAlbum != null)
                {
                    serverTrack.Album = lookupAlbum(serverTrack);
                }
                if (!String.IsNullOrEmpty(serverTrack.Album))
                {
                    string album = Normalise(serverTrack.Album);
                    List<LibraryTrack> sameAlbum = candidates.Where(c => c.Album == album).ToList();
                    if (sameAlbum.Count > 0)
                    {
                        candidates = sameAlbum;
                    }
                }
            }

            if (candidates.Count > 1)
            {
                if (duplicates == duplicatesSkip)
                {
                    skipped = true;
                    return null;
                }
                if (duplicates == duplicatesFirst)
                {
                    candidates = candidates.Take(1).ToList();
                }
            }
            return candidates;
        }

        //koito's web api root when the server url is koito's listenbrainz endpoint, otherwise null
        static string KoitoRoot(string baseUrl)
        {
            const string koitoPath = "/apis/listenbrainz/1/";
            if (baseUrl.EndsWith(koitoPath, StringComparison.OrdinalIgnoreCase))
            {
                return baseUrl.Substring(0, baseUrl.Length - koitoPath.Length) + "/";
            }
            return null;
        }

        //the user the token belongs to, null with an error when the server isn't a listenbrainz api or rejects the token
        string ListenBrainzUser(ApiClient client, string baseUrl, out string error)
        {
            error = null;
            TokenCheck check = CheckToken(client, baseUrl);
            switch (check.Result)
            {
                case TokenResult.Unreachable:
                    error = check.Error;
                    return null;
                case TokenResult.NotListenBrainz:
                    error = unsupportedServerMessage;
                    return null;
                case TokenResult.Rejected:
                    error = rejectedTokenMessage;
                    return null;
            }
            if (String.IsNullOrEmpty(check.UserName))
            {
                error = "the server didn't say which user the token belongs to";
                return null;
            }
            return check.UserName;
        }

        List<ServerTrack> FetchListenBrainzPlayCounts(ApiClient client, string baseUrl, out string error)
        {
            error = null;
            HttpStatusCode status;
            string user = ListenBrainzUser(client, baseUrl, out error);
            if (user == null)
            {
                return null;
            }

            List<ServerTrack> tracks = new List<ServerTrack>();
            for (int page = 0; page < maxPages; page++)
            {
                int offset = page * listenBrainzPageSize;
                SyncStatus("fetching play counts from the server (" + offset + ")...");
                string url = baseUrl + "stats/user/" + Uri.EscapeDataString(user) + "/recordings?range=all_time&count="
                             + listenBrainzPageSize + "&offset=" + offset;
                Dictionary<string, object> response = GetJson(client, url, out status, out error);
                if (status == HttpStatusCode.NoContent)
                {
                    if (page == 0)
                    {
                        error = "ListenBrainz hasn't calculated your statistics yet, try again later";
                        return null;
                    }
                    break;
                }
                if (status == HttpStatusCode.NotFound)
                {
                    error = unsupportedServerMessage;
                    return null;
                }
                if (response == null)
                {
                    return null;
                }

                Dictionary<string, object> payload = JsonObject(response, "payload");
                List<Dictionary<string, object>> recordings = JsonArray(payload, "recordings");
                foreach (Dictionary<string, object> recording in recordings)
                {
                    ServerTrack track = new ServerTrack
                    {
                        Title = JsonString(recording, "track_name"),
                        Credit = JsonString(recording, "artist_name"),
                        Album = JsonString(recording, "release_name"),
                        Count = JsonLong(recording, "listen_count")
                    };
                    foreach (Dictionary<string, object> artist in JsonArray(recording, "artists"))
                    {
                        track.Artists.Add(Normalise(JsonString(artist, "artist_credit_name")));
                    }
                    if (track.Title != null && track.Count > 0)
                    {
                        tracks.Add(track);
                    }
                }
                if (recordings.Count < listenBrainzPageSize || offset + recordings.Count >= JsonLong(payload, "total_recording_count"))
                {
                    break;
                }
            }
            return tracks;
        }

        List<ServerTrack> FetchKoitoPlayCounts(ApiClient client, string root, out string error)
        {
            error = null;
            List<ServerTrack> tracks = new List<ServerTrack>();
            for (int page = 1; page <= maxPages; page++)
            {
                SyncStatus("fetching play counts from the server (" + tracks.Count + ")...");
                HttpStatusCode status;
                Dictionary<string, object> response = GetJson(client, root + "apis/web/v1/top/tracks?period=all_time&limit="
                                                                      + koitoPageSize + "&page=" + page, out status, out error);
                if (status == HttpStatusCode.NotFound)
                {
                    error = unsupportedServerMessage;
                    return null;
                }
                if (response == null)
                {
                    return null;
                }

                foreach (Dictionary<string, object> ranked in JsonArray(response, "items"))
                {
                    ServerTrack track = KoitoTrack(JsonObject(ranked, "item"));
                    if (track != null)
                    {
                        tracks.Add(track);
                    }
                }
                if (!(response.ContainsKey("has_next_page") && Convert.ToBoolean(response["has_next_page"])))
                {
                    break;
                }
            }
            return tracks;
        }

        //distinct titles of the given files, as tagged
        List<string> RawTitles(string[] files)
        {
            Dictionary<string, string> titles = new Dictionary<string, string>();
            MetaDataType[] fields = { MetaDataType.TrackTitle };
            foreach (string file in files)
            {
                string[] tags;
                if (mbApiInterface.Library_GetFileTags(file, fields, out tags) && tags != null && tags.Length > 0
                    && !String.IsNullOrWhiteSpace(tags[0]) && !titles.ContainsKey(Normalise(tags[0])))
                {
                    titles[Normalise(tags[0])] = tags[0].Trim();
                }
            }
            return titles.Values.ToList();
        }

        //all-time counts for koito tracks with exactly these titles, found through koito's search
        List<ServerTrack> FetchKoitoForTitles(ApiClient client, string root, List<string> titles, out string error)
        {
            error = null;
            HttpStatusCode status;
            HashSet<long> seen = new HashSet<long>();
            List<ServerTrack> tracks = new List<ServerTrack>();
            //titles where a full search came back without the exact title, so it may have been crowded out
            HashSet<string> crowded = new HashSet<string>();
            for (int i = 0; i < titles.Count; i++)
            {
                SyncStatus("looking up selected tracks on the server (" + (i + 1) + "/" + titles.Count + ")...");
                Dictionary<string, object> results = GetJson(client, root + "apis/web/v1/search?q=" + Uri.EscapeDataString(titles[i]),
                                                             out status, out error);
                if (results == null)
                {
                    return null;
                }
                string title = Normalise(titles[i]);
                List<Dictionary<string, object>> found = JsonArray(results, "tracks");
                bool exact = false;
                foreach (Dictionary<string, object> match in found)
                {
                    long id = JsonLong(match, "id");
                    if (id <= 0 || Normalise(JsonString(match, "title")) != title)
                    {
                        continue;
                    }
                    exact = true;
                    if (!seen.Add(id))
                    {
                        continue;
                    }
                    Dictionary<string, object> item = GetJson(client, root + "apis/web/v1/track/" + id, out status, out error);
                    if (item == null)
                    {
                        if (status == HttpStatusCode.NotFound)
                        {
                            continue;
                        }
                        return null;
                    }
                    ServerTrack track = KoitoTrack(item);
                    if (track != null)
                    {
                        tracks.Add(track);
                    }
                }
                if (!exact && found.Count >= koitoSearchResultCap)
                {
                    crowded.Add(title);
                }
            }

            if (crowded.Count > 0)
            {
                //common titles can fill the search with other tracks, so take them from the full list instead
                List<ServerTrack> all = FetchKoitoPlayCounts(client, root, out error);
                if (all == null)
                {
                    return null;
                }
                tracks.AddRange(all.Where(t => crowded.Contains(Normalise(t.Title))));
            }
            return tracks;
        }

        //all-time counts for just the tracks listened to since a time, null with tooMany when a full fetch is quicker
        List<ServerTrack> FetchKoitoChanges(ApiClient client, string root, long since, out bool tooMany, out string error)
        {
            tooMany = false;
            error = null;
            List<long> trackIds = new List<long>();
            HashSet<long> seen = new HashSet<long>();
            HttpStatusCode status;
            for (int page = 1; page <= maxPages; page++)
            {
                SyncStatus("fetching new listens from the server...");
                Dictionary<string, object> response = GetJson(client, root + "apis/web/v1/listens?from=" + since + "&limit="
                                                                      + koitoPageSize + "&page=" + page, out status, out error);
                if (response == null)
                {
                    //an older koito without listen filtering still gets a full sync
                    tooMany = status != HttpStatusCode.Unauthorized && status != HttpStatusCode.Forbidden;
                    return null;
                }
                foreach (Dictionary<string, object> listen in JsonArray(response, "items"))
                {
                    long id = JsonLong(JsonObject(listen, "track"), "id");
                    if (id > 0 && seen.Add(id))
                    {
                        trackIds.Add(id);
                    }
                }
                if (trackIds.Count > incrementalTrackLimit)
                {
                    tooMany = true;
                    return null;
                }
                if (!(response.ContainsKey("has_next_page") && Convert.ToBoolean(response["has_next_page"])))
                {
                    break;
                }
            }

            List<ServerTrack> tracks = new List<ServerTrack>();
            foreach (long id in trackIds)
            {
                SyncStatus("fetching play counts from the server (" + (tracks.Count + 1) + "/" + trackIds.Count + ")...");
                Dictionary<string, object> item = GetJson(client, root + "apis/web/v1/track/" + id, out status, out error);
                if (item == null)
                {
                    if (status == HttpStatusCode.NotFound)
                    {
                        //merged or deleted since it was played
                        continue;
                    }
                    return null;
                }
                ServerTrack track = KoitoTrack(item);
                if (track != null)
                {
                    tracks.Add(track);
                }
            }
            return tracks;
        }

        static ServerTrack KoitoTrack(Dictionary<string, object> item)
        {
            ServerTrack track = new ServerTrack
            {
                Title = JsonString(item, "title"),
                AlbumId = JsonLong(item, "album_id"),
                Count = JsonLong(item, "listen_count")
            };
            List<string> names = new List<string>();
            foreach (Dictionary<string, object> artist in JsonArray(item, "artists"))
            {
                string name = JsonString(artist, "name");
                if (name != null)
                {
                    names.Add(name);
                    track.Artists.Add(Normalise(name));
                }
            }
            track.Credit = String.Join(", ", names);
            return track.Title != null && track.Count > 0 ? track : null;
        }

        string DataFolder()
        {
            string folder = String.Concat(mbApiInterface.Setting_GetPersistentStoragePath(), settingsSubfolder);
            Directory.CreateDirectory(folder);
            return folder;
        }

        //unix time of the last completed whole-library sync with this server, 0 if none
        long ReadLastSync(string baseUrl)
        {
            try
            {
                foreach (string line in File.ReadAllLines(DataFolder() + stateFileName))
                {
                    string[] parts = line.Split('\t');
                    long time;
                    if (parts.Length == 2 && parts[0] == baseUrl && long.TryParse(parts[1], out time))
                    {
                        return time;
                    }
                }
            }
            catch
            {
                //no state yet means a full sync
            }
            return 0;
        }

        void WriteLastSync(string baseUrl, long time)
        {
            try
            {
                string path = DataFolder() + stateFileName;
                List<string> lines = File.Exists(path)
                                     ? File.ReadAllLines(path).Where(l => !l.StartsWith(baseUrl + "\t", StringComparison.Ordinal)).ToList()
                                     : new List<string>();
                lines.Add(baseUrl + "\t" + time);
                File.WriteAllLines(path, lines);
            }
            catch
            {
                //the next sync is just a full one
            }
        }

        static string Timings(Stopwatch server, Stopwatch library)
        {
            return " (server " + Seconds(server) + (library != null ? ", library " + Seconds(library) : "") + ")";
        }

        static string Seconds(Stopwatch watch)
        {
            return watch.Elapsed.TotalSeconds < 10
                   ? watch.Elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture) + " s"
                   : ((int)watch.Elapsed.TotalSeconds) + " s";
        }

        string KoitoAlbumTitle(ApiClient client, string root, long albumId, Dictionary<long, string> cache)
        {
            string title;
            if (!cache.TryGetValue(albumId, out title))
            {
                HttpStatusCode status;
                string error;
                Dictionary<string, object> album = GetJson(client, root + "apis/web/v1/album/" + albumId, out status, out error);
                title = album == null ? null : JsonString(album, "title");
                cache[albumId] = title;
            }
            return title;
        }

        //get and parse a json object, waiting out listenbrainz rate limits
        static Dictionary<string, object> GetJson(ApiClient client, string url, out HttpStatusCode status, out string error)
        {
            error = null;
            HttpResponseMessage response = client.Get(url);
            status = response.StatusCode;
            string body = response.Content.ReadAsStringAsync().Result;

            IEnumerable<string> remaining;
            IEnumerable<string> resetIn;
            int remainingCount;
            int resetSeconds;
            if (response.Headers.TryGetValues("X-RateLimit-Remaining", out remaining)
                && response.Headers.TryGetValues("X-RateLimit-Reset-In", out resetIn)
                && int.TryParse(remaining.First(), out remainingCount) && remainingCount <= 1
                && int.TryParse(resetIn.First(), out resetSeconds))
            {
                Thread.Sleep(TimeSpan.FromSeconds(Math.Min(resetSeconds + 1, 60)));
            }

            if ((int)status == 401 || (int)status == 403)
            {
                error = rejectedTokenMessage;
                return null;
            }
            if (status == HttpStatusCode.NoContent || !response.IsSuccessStatusCode)
            {
                error = "the server answered HTTP " + (int)status + " " + response.ReasonPhrase;
                return null;
            }
            try
            {
                JavaScriptSerializer serializer = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
                return serializer.Deserialize<Dictionary<string, object>>(body);
            }
            catch
            {
                error = "the server's reply isn't valid JSON";
                return null;
            }
        }

        static string JsonString(Dictionary<string, object> json, string key)
        {
            object value;
            return json != null && json.TryGetValue(key, out value) && value != null ? value.ToString() : null;
        }

        static long JsonLong(Dictionary<string, object> json, string key)
        {
            object value;
            if (json != null && json.TryGetValue(key, out value) && value != null)
            {
                try
                {
                    return Convert.ToInt64(value, CultureInfo.InvariantCulture);
                }
                catch
                {
                    return 0;
                }
            }
            return 0;
        }

        static Dictionary<string, object> JsonObject(Dictionary<string, object> json, string key)
        {
            object value;
            return json != null && json.TryGetValue(key, out value) ? value as Dictionary<string, object> : null;
        }

        static List<Dictionary<string, object>> JsonArray(Dictionary<string, object> json, string key)
        {
            object value;
            List<Dictionary<string, object>> items = new List<Dictionary<string, object>>();
            if (json != null && json.TryGetValue(key, out value) && value is IEnumerable && !(value is string))
            {
                foreach (object item in (IEnumerable)value)
                {
                    Dictionary<string, object> obj = item as Dictionary<string, object>;
                    if (obj != null)
                    {
                        items.Add(obj);
                    }
                }
            }
            return items;
        }

        //library files indexed by normalised title, from the cached index plus musicbee's changes since it was saved
        Dictionary<string, List<LibraryTrack>> IndexLibrary()
        {
            string path = DataFolder() + indexFileName;
            //a little early so changes in the same second as the read are picked up next time
            DateTime indexTime = DateTime.Now.AddSeconds(-5);
            List<LibraryTrack> tracks = LoadIndexFile(path);
            List<string> toRead;

            string[] added;
            string[] updated;
            string[] deleted;
            if (tracks != null && mbApiInterface.Library_GetSyncDelta(tracks.Select(t => t.Url).ToArray(), cachedIndexTime,
                                                                       LibraryCategory.Music, out added, out updated, out deleted))
            {
                HashSet<string> gone = new HashSet<string>((deleted ?? new string[0]).Concat(updated ?? new string[0]), StringComparer.OrdinalIgnoreCase);
                tracks = tracks.Where(t => !gone.Contains(t.Url)).ToList();
                toRead = (updated ?? new string[0]).Concat(added ?? new string[0]).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            }
            else
            {
                string[] files;
                tracks = new List<LibraryTrack>();
                toRead = mbApiInterface.Library_QueryFilesEx("domain=Library", out files) && files != null ? files.ToList() : new List<string>();
            }

            MetaDataType[] fields = { MetaDataType.TrackTitle, MetaDataType.Artist, MetaDataType.MultiArtist, MetaDataType.Album };
            for (int i = 0; i < toRead.Count; i++)
            {
                if (i % 1000 == 0)
                {
                    SyncStatus("reading library tags " + i + "/" + toRead.Count + "...");
                }
                string[] tags;
                if (!mbApiInterface.Library_GetFileTags(toRead[i], fields, out tags) || tags == null || tags.Length < fields.Length)
                {
                    continue;
                }
                LibraryTrack track = new LibraryTrack
                {
                    Url = toRead[i],
                    Title = Normalise(tags[0]),
                    Artist = Normalise(tags[1]),
                    Album = Normalise(tags[3]),
                    Artists = new HashSet<string>((tags[2] ?? "").Split('\0').Select(Normalise).Where(a => a.Length > 0))
                };
                track.Artists.Add(track.Artist);
                tracks.Add(track);
            }

            if (toRead.Count > 0 || !File.Exists(path))
            {
                SaveIndexFile(path, tracks, indexTime);
            }

            Dictionary<string, List<LibraryTrack>> index = new Dictionary<string, List<LibraryTrack>>();
            foreach (LibraryTrack track in tracks)
            {
                if (track.Title.Length == 0)
                {
                    continue;
                }
                List<LibraryTrack> sameTitle;
                if (!index.TryGetValue(track.Title, out sameTitle))
                {
                    sameTitle = new List<LibraryTrack>();
                    index[track.Title] = sameTitle;
                }
                sameTitle.Add(track);
            }
            return index;
        }

        DateTime cachedIndexTime;

        //one line per file of normalised url, title, artist, artists and album, null if missing or from another version
        List<LibraryTrack> LoadIndexFile(string path)
        {
            try
            {
                if (!File.Exists(path))
                {
                    return null;
                }
                using (StreamReader reader = new StreamReader(path, Encoding.UTF8))
                {
                    string[] header = (reader.ReadLine() ?? "").Split('\t');
                    long ticks;
                    if (header.Length != 2 || header[0] != indexHeader || !long.TryParse(header[1], out ticks))
                    {
                        return null;
                    }
                    cachedIndexTime = new DateTime(ticks, DateTimeKind.Local);
                    List<LibraryTrack> tracks = new List<LibraryTrack>();
                    string line;
                    while ((line = reader.ReadLine()) != null)
                    {
                        string[] parts = line.Split('\t');
                        if (parts.Length != 5)
                        {
                            return null;
                        }
                        LibraryTrack track = new LibraryTrack
                        {
                            Url = parts[0],
                            Title = parts[1],
                            Artist = parts[2],
                            Artists = new HashSet<string>(parts[3].Split('\u001F').Where(a => a.Length > 0)),
                            Album = parts[4]
                        };
                        track.Artists.Add(track.Artist);
                        tracks.Add(track);
                    }
                    return tracks;
                }
            }
            catch
            {
                return null;
            }
        }

        void SaveIndexFile(string path, List<LibraryTrack> tracks, DateTime indexTime)
        {
            try
            {
                //write then swap so a crash mid-write can't leave a broken index
                string temp = path + ".tmp";
                using (StreamWriter writer = new StreamWriter(temp, false, new UTF8Encoding(false)))
                {
                    writer.WriteLine(indexHeader + "\t" + indexTime.Ticks);
                    foreach (LibraryTrack track in tracks)
                    {
                        writer.WriteLine(String.Join("\t", track.Url.Replace('\t', ' '), track.Title, track.Artist,
                                                     String.Join("\u001F", track.Artists.Where(a => a != track.Artist)), track.Album));
                    }
                }
                if (File.Exists(path))
                {
                    File.Replace(temp, path, null);
                }
                else
                {
                    File.Move(temp, path);
                }
            }
            catch
            {
                //the next sync just reads the whole library again
            }
        }

        //same credit, or any of the server's artists is one of the file's artists
        static bool ArtistMatches(LibraryTrack library, ServerTrack server)
        {
            if (library.Artist.Length > 0 && library.Artist == server.NormalisedCredit)
            {
                return true;
            }
            return server.Artists.Any(a => a.Length > 0 && library.Artists.Contains(a));
        }

        //case, accent, quote and whitespace insensitive form for matching
        static string Normalise(string text)
        {
            if (String.IsNullOrEmpty(text))
            {
                return "";
            }
            string decomposed = text.Trim().ToLowerInvariant().Normalize(NormalizationForm.FormD);
            StringBuilder result = new StringBuilder(decomposed.Length);
            bool space = false;
            foreach (char c in decomposed)
            {
                if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark)
                {
                    continue;
                }
                char mapped = c == '‘' || c == '’' || c == '`' ? '\''
                              : c == '“' || c == '”' ? '"'
                              : c == '‐' || c == '–' || c == '—' ? '-'
                              : c;
                if (char.IsWhiteSpace(mapped))
                {
                    space = true;
                    continue;
                }
                if (space && result.Length > 0)
                {
                    result.Append(' ');
                }
                space = false;
                result.Append(mapped);
            }
            return result.ToString().Normalize(NormalizationForm.FormC);
        }

        int ReadPlayCount(string url)
        {
            int count;
            return int.TryParse(mbApiInterface.Library_GetFileProperty(url, FilePropertyType.PlayCount), out count) ? count : 0;
        }

        //sets the library play count, committing only if musicbee doesn't apply it straight away
        bool WritePlayCount(string url, int count)
        {
            lock (syncWritesLock)
            {
                syncWrites[url] = count;
            }
            mbApiInterface.Library_SetFileTag(url, (MetaDataType)FilePropertyType.PlayCount, count.ToString());
            if (ReadPlayCount(url) != count)
            {
                mbApiInterface.Library_CommitTagsToFile(url);
            }
            return ReadPlayCount(url) == count;
        }

        //true when a PlayCountersChanged notification comes from a play count this plugin wrote
        bool IsSyncWrite(string url)
        {
            if (String.IsNullOrEmpty(url))
            {
                return false;
            }
            lock (syncWritesLock)
            {
                int written;
                if (!syncWrites.TryGetValue(url, out written))
                {
                    return false;
                }
                syncWrites.Remove(url);
                return ReadPlayCount(url) == written;
            }
        }

        void SyncStatus(string message)
        {
            try
            {
                mbApiInterface.MB_SetBackgroundTaskMessage("ScrobblerBrainz+: " + message);
            }
            catch
            {
                //status bar unavailable
            }
        }

        void SyncFailed(string error, string what = "play count sync")
        {
            SyncStatus(what + " failed: " + error);
            if (errorLog)
            {
                try
                {
                    File.AppendAllText(DataFolder() + "error.log", DateTime.Now + " " + what + " failed: " + error + Environment.NewLine);
                }
                catch
                {
                    //logging is best effort
                }
            }
        }
    }
}

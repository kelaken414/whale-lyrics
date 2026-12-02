using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Web.Script.Serialization;

namespace WhaleLyrics
{
    // Reads the local Now Playing service (default port 9863).
    // It supports Kugou and exposes /api/query + /api/query/progress.
    public static class NowPlayingClient
    {
        private const string BaseUrl = "http://127.0.0.1:9863";

        public static bool IsAvailable()
        {
            try
            {
                return !string.IsNullOrWhiteSpace(GetJson(BaseUrl + "/api/query"));
            }
            catch
            {
                return false;
            }
        }

        public static System.Collections.Generic.List<LrcLine> TryGetLyric(string title, string artist)
        {
            try
            {
                string json = GetJson(BaseUrl + "/api/lyric", 8000);
                if (string.IsNullOrWhiteSpace(json)) return null;

                var serializer = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
                var root = serializer.Deserialize<Dictionary<string, object>>(json);
                if (root == null) return null;

                string npTitle = GetString(root, "title");
                string npArtist = GetString(root, "author");
                if (!string.IsNullOrWhiteSpace(title) && !string.IsNullOrWhiteSpace(npTitle)
                    && !TitleMatches(title, npTitle)) return null;
                if (!string.IsNullOrWhiteSpace(artist) && !string.IsNullOrWhiteSpace(npArtist)
                    && !TitleMatches(artist, npArtist) && !TitleMatches(title, npArtist)) return null;

                string karaoke = GetString(root, "karaokeLyric");
                string lrc = GetString(root, "lrc");
                var lines = !string.IsNullOrWhiteSpace(karaoke)
                    ? LrcLoader.ParseLys(karaoke) : null;
                if ((lines == null || lines.Count == 0) && !string.IsNullOrWhiteSpace(lrc))
                    lines = LrcLoader.ParseText(lrc);
                if (lines == null || lines.Count == 0) return null;

                // QQ/Now Playing often puts the "title - artist" metadata line at 0s.
                lines.RemoveAll(l => l.Time < .5 && l.Text.Contains(" - "));

                string translated = GetString(root, "translatedLyric");
                if (!string.IsNullOrWhiteSpace(translated))
                {
                    var translations = LrcLoader.ParseText(translated);
                    foreach (var item in translations)
                    {
                        LrcLine best = null;
                        double bestGap = .55;
                        foreach (var line in lines)
                        {
                            double gap = Math.Abs(line.Time - item.Time);
                            if (gap < bestGap)
                            {
                                bestGap = gap;
                                best = line;
                            }
                        }
                        if (best != null && string.IsNullOrEmpty(best.Translation))
                            best.Translation = item.Text;
                    }
                }
                return lines;
            }
            catch
            {
                return null;
            }
        }

        private static bool TitleMatches(string a, string b)
        {
            double similarity = Similarity(Normalize(a), Normalize(b));
            return similarity >= .6;
        }

        private static string Normalize(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return "";
            var sb = new StringBuilder();
            foreach (char c in value.ToLowerInvariant())
            {
                if (char.IsLetterOrDigit(c)) sb.Append(c);
            }
            return sb.ToString();
        }

        private static double Similarity(string a, string b)
        {
            if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return 0;
            if (a.Contains(b) || b.Contains(a)) return 1;
            int matches = 0;
            for (int i = 0; i < b.Length; i++)
                if (a.IndexOf(b[i]) >= 0) matches++;
            return matches / (double)Math.Max(a.Length, b.Length);
        }

        public static MediaInfo TryRead()
        {
            try
            {
                string queryJson = GetJson(BaseUrl + "/api/query");
                if (string.IsNullOrWhiteSpace(queryJson)) return null;

                var serializer = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
                var root = serializer.Deserialize<Dictionary<string, object>>(queryJson);
                if (root == null) return null;

                var player = GetDict(root, "player");
                var track = GetDict(root, "track");
                if (player == null || track == null) return null;

                bool hasSong = GetBool(player, "hasSong");
                string title = GetString(track, "title");
                if (!hasSong || string.IsNullOrWhiteSpace(title)) return null;

                double position = 0;
                bool hasPosition = false;
                double duration = 0;
                bool hasDuration = false;
                if (double.TryParse(GetString(track, "duration"), NumberStyles.Float,
                    CultureInfo.InvariantCulture, out duration) && duration > 0)
                    hasDuration = true;
                string progressJson = GetJson(BaseUrl + "/api/query/progress");
                if (!string.IsNullOrWhiteSpace(progressJson))
                {
                    var progressRoot = serializer.Deserialize<Dictionary<string, object>>(progressJson);
                    object progressValue;
                    if (progressRoot != null && progressRoot.TryGetValue("progress", out progressValue)
                        && progressValue != null)
                    {
                        double ms;
                        if (double.TryParse(Convert.ToString(progressValue, CultureInfo.InvariantCulture),
                            NumberStyles.Float, CultureInfo.InvariantCulture, out ms))
                        {
                            position = ms / 1000.0;
                            hasPosition = true;
                        }
                    }
                }

                return new MediaInfo
                {
                    HasSession = true,
                    App = "NowPlaying",
                    Title = title,
                    Artist = GetString(track, "author"),
                    Playing = !GetBool(player, "isPaused"),
                    HasPosition = hasPosition,
                    Position = position,
                    HasDuration = hasDuration,
                    Duration = duration,
                    RepeatMode = GetString(player, "repeatType")
                };
            }
            catch
            {
                return null;
            }
        }

        private static Dictionary<string, object> GetDict(Dictionary<string, object> root, string key)
        {
            object value;
            return root != null && root.TryGetValue(key, out value)
                ? value as Dictionary<string, object> : null;
        }

        private static string GetString(Dictionary<string, object> dict, string key)
        {
            object value;
            return dict != null && dict.TryGetValue(key, out value) && value != null
                ? Convert.ToString(value, CultureInfo.InvariantCulture) : "";
        }

        private static bool GetBool(Dictionary<string, object> dict, string key)
        {
            object value;
            if (dict == null || !dict.TryGetValue(key, out value) || value == null) return false;
            bool result;
            return bool.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), out result) && result;
        }

        private static string GetJson(string url, int timeoutMs = 350)
        {
            var request = (HttpWebRequest)WebRequest.Create(url);
            request.Method = "GET";
            request.Accept = "application/json";
            request.Proxy = null;
            request.Timeout = timeoutMs;
            request.ReadWriteTimeout = timeoutMs;
            using (var response = (HttpWebResponse)request.GetResponse())
            using (var reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8))
                return reader.ReadToEnd();
        }
    }
}

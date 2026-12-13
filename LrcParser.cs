using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace WhaleLyrics
{
    public sealed class LrcLine
    {
        public double Time;
        public string Text = "";
        public string Translation = "";
        public double[] CharStarts;
        public double[] CharEnds;
    }

    public static class LrcLoader
    {
        private static readonly Regex TimeTag = new Regex(
            @"\[(\d{1,3}):(\d{2})(?:[.:](\d{1,3}))?\]",
            RegexOptions.Compiled);

        private static readonly Regex LysHeader = new Regex(
            @"^\[(\d+)\]",
            RegexOptions.Compiled);

        private static readonly Regex QrcHeader = new Regex(
            @"^\[(\d+),(\d+)\](.*)$",
            RegexOptions.Compiled);

        private static readonly Regex LysWord = new Regex(
            @"\((\d+),(\d+)\)",
            RegexOptions.Compiled);

        private static readonly Regex CreditLine = new Regex(
            @"^\s*(作词|作曲|编曲|制作人|词|曲|混音|母带|和声|录音|原唱|演唱|Producer|Composer|Lyricist|Arranger|Mixing|Mastering|Guitar|Bass|Drums|Piano|Strings)\b[^:：]{0,28}[:：]",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        public static List<LrcLine> Load(string title, string artist, bool forceFresh = false)
        {
            string searchTitle = CleanTitle(title);
            var local = LoadLocal(searchTitle, artist);
            if (local != null) return local;

            // 优先按当前歌名/歌手查网易云：NexBox 的歌词缓存偶尔会串上一首。
            var netease = FetchNetease(searchTitle, artist);
            if (netease != null && netease.Count > 0) return netease;

            // 强制刷新时跳过 NexBox 的歌词缓存，避免把上一首串回来。
            if (!forceFresh)
            {
                var nexBox = NexBoxClient.TryGetLyrics(title, artist);
                if (nexBox != null && nexBox.Count > 0)
                    return AttachNeteaseTranslations(nexBox, searchTitle, artist);
            }

            var nowPlaying = NowPlayingClient.TryGetLyric(searchTitle, artist);
            if (nowPlaying != null && nowPlaying.Count > 0) return nowPlaying;
            return FetchLrclib(searchTitle, artist);
        }

        private static string CleanTitle(string title)
        {
            string value = (title ?? "").Trim();
            value = Regex.Replace(value, @"\.(mp3|flac|m4a|wav|ogg|aac)$", "",
                RegexOptions.IgnoreCase);
            return value.Trim();
        }

        /// <summary>
        /// NexBox 只给原文，网易云的 tlyric 有官方译文。
        /// 按时间就近匹配，只补空翻译，不覆盖已有译文。
        /// </summary>
        private static List<LrcLine> AttachNeteaseTranslations(
            List<LrcLine> lines, string title, string artist)
        {
            if (lines == null || lines.Count == 0 || string.IsNullOrWhiteSpace(title)) return lines;
            var translated = FetchNetease(title, artist);
            if (translated == null || translated.Count == 0) return lines;

            foreach (var item in translated)
            {
                if (string.IsNullOrWhiteSpace(item.Translation)) continue;
                LrcLine best = null;
                double bestGap = 0.8;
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
                    best.Translation = item.Translation;
            }
            return lines;
        }

        public static List<LrcLine> Demo()
        {
            return new List<LrcLine>
            {
                new LrcLine { Time = 0, Text = "想带你从多云到转晴", Translation = "Want to take you from cloudy to clear" },
                new LrcLine { Time = 4, Text = "想带你从吵闹到安宁", Translation = "Want to take you from noisy to quiet" },
                new LrcLine { Time = 8, Text = "想为你整理衬衣", Translation = "Want to tidy your shirt for you" },
                new LrcLine { Time = 12, Text = "想带你从多云到转晴", Translation = "Want to take you from cloudy to clear" },
                new LrcLine { Time = 16, Text = "想带你从吵闹到安宁", Translation = "Want to take you from noisy to quiet" },
                new LrcLine { Time = 20, Text = "想为你整理衬衣", Translation = "Want to tidy your shirt for you" },
                new LrcLine { Time = 24, Text = "想带你从多云到转晴", Translation = "Want to take you from cloudy to clear" }
            };
        }

        private static List<LrcLine> LoadLocal(string title, string artist)
        {
            try
            {
                string folder = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "lyrics");
                if (!Directory.Exists(folder)) Directory.CreateDirectory(folder);
                if (string.IsNullOrWhiteSpace(title)) return null;

                string nt = Normalize(title);
                string na = Normalize(artist);
                FileInfo best = null;
                int bestScore = 0;

                foreach (string path in Directory.GetFiles(folder, "*.lrc", SearchOption.AllDirectories))
                {
                    string name = Normalize(Path.GetFileNameWithoutExtension(path));
                    int score = 0;
                    if (name.Contains(nt) || nt.Contains(name)) score += 10;
                    if (!string.IsNullOrEmpty(na) && (name.Contains(na) || na.Contains(name))) score += 4;
                    if (score > bestScore)
                    {
                        bestScore = score;
                        best = new FileInfo(path);
                    }
                }

                if (best == null || bestScore == 0) return null;
                string text = ReadText(best.FullName);
                var parsed = ParseText(text);
                return parsed.Count > 0 ? parsed : null;
            }
            catch
            {
                return null;
            }
        }

        private static string ReadText(string path)
        {
            byte[] bytes = File.ReadAllBytes(path);
            try
            {
                string utf8 = new UTF8Encoding(false, true).GetString(bytes);
                return utf8;
            }
            catch
            {
                return Encoding.Default.GetString(bytes);
            }
        }

        private static List<LrcLine> FetchLrclib(string title, string artist)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(title)) return null;
                ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072;

                string url = "https://lrclib.net/api/search?track_name=" + Uri.EscapeDataString(title);
                if (!string.IsNullOrWhiteSpace(artist))
                    url += "&artist_name=" + Uri.EscapeDataString(artist);

                var request = (HttpWebRequest)WebRequest.Create(url);
                request.UserAgent = "WhaleLyrics/1.0 (desktop lyrics overlay; personal use)";
                request.Accept = "application/json";
                request.Timeout = 9000;
                request.ReadWriteTimeout = 9000;

                string json;
                using (var response = (HttpWebResponse)request.GetResponse())
                using (var reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8))
                    json = reader.ReadToEnd();

                var serializer = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
                var array = serializer.Deserialize<object[]>(json);
                if (array == null) return null;

                foreach (var entry in array)
                {
                    var dict = entry as Dictionary<string, object>;
                    if (dict == null) continue;
                    object value;
                    if (!dict.TryGetValue("syncedLyrics", out value)) continue;
                    string synced = value as string;
                    if (string.IsNullOrWhiteSpace(synced)) continue;
                    var parsed = ParseText(synced);
                    if (parsed.Count > 0) return parsed;
                }
            }
            catch
            {
            }
            return null;
        }

        private static List<LrcLine> FetchNetease(string title, string artist)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(title)) return null;
                ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072;
                string query = (title + " " + artist).Trim();
                string searchUrl = "https://music.163.com/api/search/get/web?csrf_token=&s="
                    + Uri.EscapeDataString(query) + "&type=1&offset=0&limit=8";

                string searchJson = GetJson(searchUrl);
                if (string.IsNullOrWhiteSpace(searchJson)) return null;

                var serializer = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
                var root = serializer.Deserialize<Dictionary<string, object>>(searchJson);
                if (root == null || !root.ContainsKey("result")) return null;

                var result = root["result"] as Dictionary<string, object>;
                if (result == null || !result.ContainsKey("songs")) return null;

                var songs = result["songs"] as System.Collections.IList;
                if (songs == null || songs.Count == 0) return null;

                int tried = 0;
                foreach (var entry in songs)
                {
                    if (++tried > 6) break;
                    var song = entry as Dictionary<string, object>;
                    if (song == null || !song.ContainsKey("id")) continue;

                    long songId = Convert.ToInt64(song["id"], CultureInfo.InvariantCulture);
                    if (songId <= 0) continue;

                    string lyricUrl = "https://music.163.com/api/song/lyric?id=" + songId + "&lv=1&kv=1&tv=-1";
                    string lyricJson = GetJson(lyricUrl);
                    if (string.IsNullOrWhiteSpace(lyricJson)) continue;

                    var lyricRoot = serializer.Deserialize<Dictionary<string, object>>(lyricJson);
                    if (lyricRoot == null || !lyricRoot.ContainsKey("lrc")) continue;
                    var lrc = lyricRoot["lrc"] as Dictionary<string, object>;
                    if (lrc == null || !lrc.ContainsKey("lyric")) continue;
                    string lyricText = lrc["lyric"] as string;
                    if (string.IsNullOrWhiteSpace(lyricText)) continue;

                    string transText = "";
                    if (lyricRoot.ContainsKey("tlyric"))
                    {
                        var trans = lyricRoot["tlyric"] as Dictionary<string, object>;
                        if (trans != null && trans.ContainsKey("lyric"))
                            transText = trans["lyric"] as string;
                    }

                    var parsed = ParseText(lyricText);
                    if (parsed.Count == 0) continue;
                    if (!string.IsNullOrWhiteSpace(transText))
                    {
                        var translated = ParseText(transText);
                        foreach (var item in translated)
                        {
                            LrcLine best = null;
                            double bestGap = .5;
                            foreach (var line in parsed)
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
                    return parsed;
                }
                return null;
            }
            catch
            {
                return null;
            }
        }

        private static string GetJson(string url)
        {
            var request = (HttpWebRequest)WebRequest.Create(url);
            request.UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) WhaleLyrics/1.0";
            request.Referer = "https://music.163.com/";
            request.Accept = "application/json";
            request.Timeout = 9000;
            request.ReadWriteTimeout = 9000;
            using (var response = (HttpWebResponse)request.GetResponse())
            using (var reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8))
                return reader.ReadToEnd();
        }

        // LYS (Lyricify Syllable) or QRC word-level lyrics returned by Now Playing.
        // LYS: [0]想(120,180)带(300,220)你(520,200)
        // QRC: [0,121]想(0,180)带(180,220)你(400,200)
        public static List<LrcLine> ParseLys(string text)
        {
            var result = new List<LrcLine>();
            if (string.IsNullOrWhiteSpace(text)) return result;

            // Now Playing may return QRC inside an XML attribute.
            if (text.IndexOf("<QrcInfos", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                var content = Regex.Match(text, "LyricContent=\"(.*?)\"", RegexOptions.Singleline);
                if (!content.Success) return result;
                text = WebUtility.HtmlDecode(content.Groups[1].Value);
            }

            foreach (string raw in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("[from:")) continue;

                bool isQrc = false;
                long lineStartMs = 0;
                string rest;
                var qrcHeader = QrcHeader.Match(line);
                if (qrcHeader.Success)
                {
                    isQrc = true;
                    long.TryParse(qrcHeader.Groups[1].Value, NumberStyles.Integer,
                        CultureInfo.InvariantCulture, out lineStartMs);
                    rest = qrcHeader.Groups[3].Value;
                }
                else
                {
                    var lysHeader = LysHeader.Match(line);
                    if (!lysHeader.Success) continue;
                    rest = line.Substring(lysHeader.Length);
                }

                var words = LysWord.Matches(rest);
                if (words.Count == 0) continue;

                var chars = new StringBuilder();
                var starts = new List<double>();
                var ends = new List<double>();
                int pos = 0;
                foreach (Match match in words)
                {
                    string word = rest.Substring(pos, match.Index - pos);
                    pos = match.Index + match.Length;
                    if (word.Length == 0) continue;

                    long startMs, durationMs;
                    if (!long.TryParse(match.Groups[1].Value, NumberStyles.Integer,
                        CultureInfo.InvariantCulture, out startMs)) continue;
                    if (!long.TryParse(match.Groups[2].Value, NumberStyles.Integer,
                        CultureInfo.InvariantCulture, out durationMs)) continue;
                    if (durationMs < 0) durationMs = 0;
                    if (isQrc) startMs += lineStartMs;

                    chars.Append(word);
                    for (int i = 0; i < word.Length; i++)
                    {
                        starts.Add((startMs + durationMs * (double)i / word.Length) / 1000.0);
                        ends.Add((startMs + durationMs * (double)(i + 1) / word.Length) / 1000.0);
                    }
                }

                if (chars.Length == 0) continue;
                result.Add(new LrcLine
                {
                    Time = starts.Count > 0 ? starts[0] : 0,
                    Text = chars.ToString(),
                    CharStarts = starts.ToArray(),
                    CharEnds = ends.ToArray()
                });
            }

            result.Sort((a, b) => a.Time.CompareTo(b.Time));
            return result;
        }

        public static List<LrcLine> ParseText(string text)
        {
            var result = new List<LrcLine>();
            if (string.IsNullOrWhiteSpace(text)) return result;

            foreach (string raw in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
            {
                string line = raw.Trim().TrimStart('\uFEFF');
                if (line.Length == 0) continue;

                var matches = TimeTag.Matches(line);
                if (matches.Count == 0) continue;

                string lyric = TimeTag.Replace(line, "").Trim();
                if (lyric.Length == 0) continue;
                if (CreditLine.IsMatch(lyric)) continue;
                if (lyric.StartsWith("[") && lyric.EndsWith("]")) continue;

                foreach (Match m in matches)
                {
                    int minutes = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                    int seconds = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
                    string frac = m.Groups[3].Success ? m.Groups[3].Value : "0";
                    int ms = frac.Length == 1 ? int.Parse(frac) * 100 :
                             frac.Length == 2 ? int.Parse(frac) * 10 :
                             int.Parse(frac.Substring(0, 3));
                    result.Add(new LrcLine
                    {
                        Time = minutes * 60 + seconds + ms / 1000.0,
                        Text = lyric
                    });
                }
            }

            if (result.Count == 0)
            {
                int index = 0;
                foreach (string line in text.Split('\n'))
                {
                    string lyric = line.Trim();
                    if (lyric.Length == 0) continue;
                    result.Add(new LrcLine { Time = index * 4.0, Text = lyric });
                    index++;
                }
            }

            result = result.OrderBy(x => x.Time).ToList();
            MergeSameTime(result);
            return result;
        }

        private static void MergeSameTime(List<LrcLine> lines)
        {
            for (int i = 0; i + 1 < lines.Count; )
            {
                LrcLine current = lines[i];
                LrcLine next = lines[i + 1];
                if (Math.Abs(current.Time - next.Time) < .12
                    && !string.IsNullOrWhiteSpace(next.Text)
                    && current.Text != next.Text)
                {
                    if (string.IsNullOrEmpty(current.Translation))
                        current.Translation = next.Text;
                    lines.RemoveAt(i + 1);
                }
                else
                {
                    i++;
                }
            }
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
    }
}


using System;
using System.Linq;
using System.Threading;
using Windows.Foundation;
using Windows.Media.Control;

namespace WhaleLyrics
{
    public sealed class MediaInfo
    {
        public string Title = "";
        public string Artist = "";
        public string App = "";
        public bool Playing;
        public bool HasSession;
        public bool HasPosition;
        public double Position;
        public bool HasDuration;
        public double Duration;
        public string RepeatMode = "";
    }

    public static class MediaProbe
    {
        public static MediaInfo Read()
        {
            try
            {
                // NexBox 自带播放器有精确位置；优先它，失败再退回 Now Playing / SMTC。
                var nexBox = NexBoxClient.TryRead();
                if (nexBox != null && nexBox.HasPosition) return nexBox;

                var nowPlaying = NowPlayingClient.TryRead();
                if (nowPlaying != null && nowPlaying.HasPosition) return nowPlaying;

                var manager = Wait(GlobalSystemMediaTransportControlsSessionManager.RequestAsync());
                var sessions = manager.GetSessions();
                var session = sessions.FirstOrDefault(x =>
                    (x.SourceAppUserModelId ?? "").ToLowerInvariant().Contains("kugou"));
                if (session == null) session = manager.GetCurrentSession();
                if (session == null) return new MediaInfo();

                var props = Wait(session.TryGetMediaPropertiesAsync());
                var playback = session.GetPlaybackInfo();

                bool hasPosition = false;
                double position = 0;
                try
                {
                    var timelineMethod = session.GetType().GetMethod("TryGetTimelineProperties");
                    if (timelineMethod == null)
                        timelineMethod = session.GetType().GetMethod("GetTimelineProperties");

                    if (timelineMethod != null)
                    {
                        var timeline = timelineMethod.Invoke(session, null);
                        if (timeline != null)
                        {
                            var positionProperty = timeline.GetType().GetProperty("Position");
                            var startProperty = timeline.GetType().GetProperty("StartTime");
                            var endProperty = timeline.GetType().GetProperty("EndTime");
                            if (positionProperty != null)
                            {
                                var positionValue = positionProperty.GetValue(timeline, null);
                                if (positionValue is TimeSpan)
                                {
                                    var start = startProperty == null ? TimeSpan.Zero : (TimeSpan)startProperty.GetValue(timeline, null);
                                    var end = endProperty == null ? TimeSpan.Zero : (TimeSpan)endProperty.GetValue(timeline, null);
                                    var pos = (TimeSpan)positionValue;
                                    if (pos > TimeSpan.Zero || end > start)
                                    {
                                        position = pos.TotalSeconds;
                                        hasPosition = true;
                                    }
                                }
                            }
                        }
                    }
                }
                catch
                {
                }

                return new MediaInfo
                {
                    HasSession = true,
                    App = session.SourceAppUserModelId ?? "",
                    Title = props.Title ?? "",
                    Artist = props.Artist ?? "",
                    Playing = playback.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing,
                    HasPosition = hasPosition,
                    Position = position
                };
            }
            catch
            {
                return new MediaInfo();
            }
        }

        private static T Wait<T>(IAsyncOperation<T> operation)
        {
            while (operation.Status == AsyncStatus.Started) Thread.Sleep(10);
            if (operation.Status == AsyncStatus.Error) throw operation.ErrorCode;
            return operation.GetResults();
        }
    }
}

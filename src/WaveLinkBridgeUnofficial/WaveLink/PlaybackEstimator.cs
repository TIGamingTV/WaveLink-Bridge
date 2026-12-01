namespace WaveLinkBridgeUnofficial.WaveLink;

/// <summary>
/// Remaining-time estimate for Soundboard sounds. Wave Link reports playback only as <c>progress</c>
/// (0..1, the value Elgato's plugin draws its progress ring from) - no duration - so the rate is
/// measured: progress gained over wall time since the sound started. Once measured, a sound's length
/// is remembered, so its next play shows a countdown from the first update. A progress drop (restart,
/// loop) starts a new measurement. Not thread-safe; the client calls it under its cache lock.
/// </summary>
public sealed class PlaybackEstimator
{
	/// <summary>Shortest window a rate is measured over, so one jittery update cannot skew it.</summary>
	private static readonly TimeSpan MinimumWindow = TimeSpan.FromMilliseconds(500);

	private const double MinimumProgressGain = 0.005;

	private readonly Dictionary<string, Track> _tracks = new(StringComparer.OrdinalIgnoreCase);
	private readonly Dictionary<string, double> _knownSeconds = new(StringComparer.OrdinalIgnoreCase);

	/// <summary>Feeds one observation. <paramref name="progress"/> may be null when Wave Link only
	/// reported a play-state change.</summary>
	public void Observe(string soundId, bool isPlaying, double? progress, DateTimeOffset now)
	{
		if (!isPlaying)
		{
			_tracks.Remove(soundId);
			return;
		}

		double p = Math.Clamp(progress ?? (_tracks.TryGetValue(soundId, out var current) ? current.LastProgress : 0), 0, 1);
		if (!_tracks.TryGetValue(soundId, out var track) || p < track.LastProgress - 0.01)
		{
			_tracks[soundId] = new Track(now, p, now, p);
			return;
		}

		track.LastAt = now;
		track.LastProgress = p;
		var window = now - track.AnchorAt;
		double gained = p - track.AnchorProgress;
		if (window >= MinimumWindow && gained >= MinimumProgressGain)
		{
			_knownSeconds[soundId] = window.TotalSeconds / gained;
		}
	}

	/// <summary>Seconds left, extrapolated to <paramref name="now"/>; null when the sound is not playing
	/// or its length is not known yet.</summary>
	public double? RemainingSeconds(string soundId, DateTimeOffset now)
	{
		if (!_tracks.TryGetValue(soundId, out var track) || !_knownSeconds.TryGetValue(soundId, out double length) || length <= 0)
		{
			return null;
		}

		double elapsedSinceUpdate = Math.Max(0, (now - track.LastAt).TotalSeconds);
		double progressNow = Math.Min(1, track.LastProgress + (elapsedSinceUpdate / length));
		return Math.Max(0, (1 - progressNow) * length);
	}

	/// <summary>Progress extrapolated to <paramref name="now"/>, or the last reported value when the
	/// length is unknown; null when not playing.</summary>
	public double? Progress(string soundId, DateTimeOffset now)
	{
		if (!_tracks.TryGetValue(soundId, out var track))
		{
			return null;
		}

		if (!_knownSeconds.TryGetValue(soundId, out double length) || length <= 0)
		{
			return track.LastProgress;
		}

		return Math.Min(1, track.LastProgress + (Math.Max(0, (now - track.LastAt).TotalSeconds) / length));
	}

	/// <summary>Measured length in seconds, when known.</summary>
	public double? KnownLength(string soundId) =>
		_knownSeconds.TryGetValue(soundId, out double length) ? length : null;

	private sealed class Track(DateTimeOffset anchorAt, double anchorProgress, DateTimeOffset lastAt, double lastProgress)
	{
		public DateTimeOffset AnchorAt { get; } = anchorAt;

		public double AnchorProgress { get; } = anchorProgress;

		public DateTimeOffset LastAt { get; set; } = lastAt;

		public double LastProgress { get; set; } = lastProgress;
	}
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Windows.Devices.Enumeration;
using Windows.Graphics.Imaging;
using Windows.Media;
using Windows.Media.Capture;
using Windows.Media.Capture.Frames;
using Windows.Media.FaceAnalysis;
using Windows.Media.MediaProperties;

namespace Reef.Engine;

/// <summary>
/// Head tracking: watches a webcam with the face tracker built into Windows and works out where the viewer's
/// head is. Frames are looked at here, on this computer, a few times a second at low resolution, and thrown
/// away straight after; nothing is recorded, kept or sent anywhere.
///
/// Read Head (on the drawing thread, with Update called once a frame): x to the viewer's right, y up, in units
/// of about the screen's half height; z towards the screen. It is measured from where the head usually is (that
/// slowly follows the viewer, so sitting off to one side, or a camera mounted off-centre, still gives the
/// straight-on picture), smoothed, and eases back to zero when no face is seen.
/// </summary>
public sealed class HeadTracker : IDisposable
{
	/// <summary>The cameras Windows knows of: device id and name.</summary>
	public static List<(string id, string name)> Cameras()
	{
		var list = new List<(string, string)>();
		try
		{
			var all = DeviceInformation.FindAllAsync(DeviceClass.VideoCapture).AsTask().GetAwaiter().GetResult();
			foreach (DeviceInformation d in all)
				if (d.IsEnabled) list.Add((d.Id, d.Name));
		}
		catch (Exception ex) { Log.Write("head tracking: listing cameras: " + ex.Message); }
		return list;
	}

	/// <summary>What the tracker is doing, in a few words for the settings window.</summary>
	public volatile string Status = "Starting the camera…";

	/// <summary>True while a face is in view (seen in the last half second).</summary>
	public bool FaceInView => _haveSample && (Now() - _sampleTime) < 0.5;

	public Vector3 Head { get; private set; }

	/// <summary>Counts, for checking: frames delivered by the camera, frames looked at, faces found; the last error.</summary>
	public int Frames, Looked, Found;
	public string LastError = "";

	private readonly string _deviceId;
	private MediaCapture? _capture;
	private MediaFrameReader? _reader;
	private FaceTracker? _faces;
	private int _busy;
	private int _mode;
	private readonly System.Collections.Concurrent.ConcurrentQueue<FaceDetector> _finders = new();
	private volatile bool _disposed, _paused;
	private double _lastProcess;

	// the latest measurement, from the camera thread: face middle (-1..1 across, mirrored so + is the viewer's
	// right; up in the same units) and face width (fraction of the frame)
	private readonly object _lock = new();
	private Vector3 _sample;
	private double _sampleTime;
	private bool _haveSample;

	// where the head usually is, and the smoothed result
	private Vector3 _neutral;
	private bool _neutralSet;
	private double _lostFor;

	private static readonly Stopwatch s_clock = Stopwatch.StartNew();
	private static double Now() => s_clock.Elapsed.TotalSeconds;

	public HeadTracker(string deviceId)
	{
		_deviceId = deviceId ?? "";
		Task.Run(StartAsync);
	}

	private async Task StartAsync()
	{
		try
		{
			if (!FaceTracker.IsSupported) { Status = "This version of Windows has no face tracker."; return; }
			_faces = await FaceTracker.CreateAsync();
			string id = _deviceId;
			var cams = Cameras();
			if (cams.Count == 0) { Status = "No camera found."; return; }
			if (id.Length == 0 || !cams.Any(c => c.id == id)) id = cams[0].id;
			string name = cams.First(c => c.id == id).name;

			// Control of the camera first, so it can be asked for a small picture: left to itself a webcam sends its
			// biggest (often a 1080p compressed stream), and decoding and shrinking that 30 times a second kept the
			// graphics chip that drives the screen busy - enough to halve the frame rate on a laptop. If another
			// app has the camera, look at what it is sending instead.
			MediaCapture cap = null;
			MediaCaptureSharingMode got = MediaCaptureSharingMode.SharedReadOnly;
			foreach (var sharing in new[] { MediaCaptureSharingMode.ExclusiveControl, MediaCaptureSharingMode.SharedReadOnly })
			{
				try
				{
					cap = new MediaCapture();
					await cap.InitializeAsync(new MediaCaptureInitializationSettings
					{
						VideoDeviceId = id,
						StreamingCaptureMode = StreamingCaptureMode.Video,
						MemoryPreference = MediaCaptureMemoryPreference.Cpu,
						SharingMode = sharing,
					});
					got = sharing;
					break;
				}
				catch (UnauthorizedAccessException)
				{
					cap?.Dispose(); cap = null;
					Status = "Windows is blocking the camera. Allow it in Settings › Privacy › Camera › Let desktop apps access your camera.";
					return;
				}
				catch (Exception ex)
				{
					Log.Write($"head tracking: opening {name} ({sharing}): {ex.Message}");
					cap?.Dispose(); cap = null;
				}
			}
			if (cap == null) { Status = "Couldn't open the camera (is another app using it?)."; return; }
			if (_disposed) { cap.Dispose(); return; }
			_capture = cap;

			MediaFrameSource src = cap.FrameSources.Values.FirstOrDefault(s => s.Info.SourceKind == MediaFrameSourceKind.Color && s.Info.MediaStreamType == MediaStreamType.VideoPreview)
				?? cap.FrameSources.Values.FirstOrDefault(s => s.Info.SourceKind == MediaFrameSourceKind.Color);
			if (src == null) { Status = "The camera gives no colour picture."; return; }
			// a small picture is plenty for a face: the smallest the camera offers from 320 wide up, uncompressed if
			// it can (no decoding), at no more than 30 frames a second
			MediaFrameFormat fmt = src.CurrentFormat;
			if (got == MediaCaptureSharingMode.ExclusiveControl)
			{
				MediaFrameFormat best = null;
				long bestScore = long.MaxValue;
				foreach (MediaFrameFormat f in src.SupportedFormats)
				{
					uint w = f.VideoFormat.Width, h = f.VideoFormat.Height;
					double fps = f.FrameRate.Denominator == 0 ? 30 : f.FrameRate.Numerator / (double)f.FrameRate.Denominator;
					if (w < 320 || h < 180 || fps > 31) continue;
					bool raw = !string.Equals(f.Subtype, MediaEncodingSubtypes.Mjpg, StringComparison.OrdinalIgnoreCase);
					long score = (long)w * h * (raw ? 1 : 4) + (fps < 14 ? 4_000_000 : 0);
					if (score < bestScore) { bestScore = score; best = f; }
				}
				if (best != null)
				{
					try { await src.SetFormatAsync(best); fmt = best; }
					catch (Exception ex) { Log.Write("head tracking: couldn't set a small format: " + ex.Message); }
				}
			}
			uint fw = fmt?.VideoFormat?.Width ?? 0, fh = fmt?.VideoFormat?.Height ?? 0;
			Log.Write($"head tracking: camera format {fmt?.Subtype} {fw}x{fh} ({got})");
			// (only shrink it if the camera is still sending something big)
			_reader = fw > 0 && fw <= 680
				? await cap.CreateFrameReaderAsync(src, MediaEncodingSubtypes.Nv12)
				: await cap.CreateFrameReaderAsync(src, MediaEncodingSubtypes.Nv12, new BitmapSize { Width = 320, Height = 240 });
			_reader.AcquisitionMode = MediaFrameReaderAcquisitionMode.Realtime;
			_reader.FrameArrived += OnFrame;
			var st = await _reader.StartAsync();
			if (st != MediaFrameReaderStartStatus.Success) { Status = "The camera wouldn't start (" + st + ")."; return; }
			Status = "Looking for a face (" + name + ")";
			Log.Write("head tracking: started on " + name);
		}
		catch (Exception ex)
		{
			Status = "The camera couldn't be started.";
			Log.Write("head tracking: " + ex);
		}
	}

	private void OnFrame(MediaFrameReader sender, MediaFrameArrivedEventArgs args)
	{
		if (_disposed || _paused) return;
		Interlocked.Increment(ref Frames);
		double t = Now();
		// as many looks as the face finder keeps up with, up to 30 a second
		if (t - _lastProcess < 1.0 / 30.0) return;
		// two frames can be looked at side by side (the still-picture face finder takes longer than a camera
		// frame), so the measurements come twice as often and each is fresher; the video tracker one at a time
		int most = _mode < 2 ? 1 : 2;
		if (Interlocked.Increment(ref _busy) > most) { Interlocked.Decrement(ref _busy); return; }
		_lastProcess = t;
		_ = Process(sender, t);
	}

	private async Task Process(MediaFrameReader reader, double t)
	{
		try
		{
			using MediaFrameReference frame = reader.TryAcquireLatestFrame();
			SoftwareBitmap bmp = frame?.VideoMediaFrame?.SoftwareBitmap;
			if (bmp == null || _faces == null) return;
			int w = bmp.PixelWidth, h = bmp.PixelHeight;
			IList<DetectedFace> found;
			int mode = _mode;
			try
			{
				// the face tracker (made for video) first; if this camera's frames upset it, a grey copy of
				// each frame, then the still-picture face finder, as it comes and then grey
				SoftwareBitmap use = bmp;
				SoftwareBitmap grey = null;
				if (mode == 1 || mode == 3 || (mode == 2 && !FaceDetector.IsBitmapPixelFormatSupported(bmp.BitmapPixelFormat)))
					use = grey = SoftwareBitmap.Convert(bmp, BitmapPixelFormat.Gray8);
				try
				{
					if (mode < 2)
					{
						using VideoFrame vf = VideoFrame.CreateWithSoftwareBitmap(use);
						found = await _faces.ProcessNextFrameAsync(vf);
					}
					else
					{
						if (!_finders.TryDequeue(out FaceDetector fd)) fd = await FaceDetector.CreateAsync();
						try { found = await fd.DetectFacesAsync(use); }
						finally { _finders.Enqueue(fd); }
					}
				}
				finally { grey?.Dispose(); }
			}
			catch (Exception ex)
			{
				if (LastError.Length < 300) LastError += $" [{mode}] {bmp.BitmapPixelFormat} {w}x{h} 0x{ex.HResult:X8} {ex.Message}".TrimEnd();
				Log.Write($"head tracking: way {mode} failed: 0x{ex.HResult:X8} {ex.Message}");
				if (mode < 3) _mode = mode + 1;
				return;
			}
			Interlocked.Increment(ref Looked);
			if (found == null || found.Count == 0) { if (!FaceInView) Status = "Looking for a face"; return; }
			// the biggest face is the one nearest the screen
			BitmapBounds b = found.OrderByDescending(f => f.FaceBox.Width * f.FaceBox.Height).First().FaceBox;
			float cx = (b.X + b.Width * 0.5f) / w * 2f - 1f;
			// (the eyes are a little above the middle of the face box)
			float cy = (b.Y + b.Height * 0.42f) / h * 2f - 1f;
			// the camera sees the viewer face on: their right is the picture's left
			var s = new Vector3(-cx, -cy * h / (float)w, b.Width / (float)w);
			Interlocked.Increment(ref Found);
			// (two at once can finish out of order: only ever move on to a newer frame)
			lock (_lock) { if (t > _sampleTime) { _sample = s; _sampleTime = t; _haveSample = true; } }
			Status = "Face found";
		}
		catch (Exception ex)
		{
			if (!_disposed && LastError.Length < 200) { LastError += $" | {ex.GetType().Name} 0x{ex.HResult:X8} {ex.Message}"; Log.Write("head tracking frame: " + ex.Message); }
		}
		finally { Interlocked.Decrement(ref _busy); }
	}

	/// <summary>Stop looking for a while (the wallpaper is paused) - the frames are still delivered but ignored.</summary>
	public bool Paused { get => _paused; set => _paused = value; }

	/// <summary>Once a frame, on the drawing thread: smooth the latest measurement into Head.</summary>
	public void Update(float dt)
	{
		dt = Math.Clamp(dt, 0f, 0.1f);
		Vector3 s; double st; bool have;
		lock (_lock) { s = _sample; st = _sampleTime; have = _haveSample; }
		double now = Now();
		bool fresh = have && now - st < 0.6;
		Vector3 target = Vector3.Zero;
		if (fresh)
		{
			_lostFor = 0;
			if (!_neutralSet) { _neutral = s; _neutralSet = true; _filt = Vector3.Zero; _vel = Vector3.Zero; _zf = 0f; _lastSampleT = st; }
			if (st != _lastSampleT)
			{
				// a new measurement (they come about 10-15 times a second, unevenly)
				float ds = (float)Math.Clamp(st - _lastSampleT, 0.02, 0.5);
				_lastSampleT = st;
				// where the head usually is follows slowly (about a minute), so leaning is seen and sitting still isn't
				_neutral += (s - _neutral) * (1f - MathF.Exp(-ds / 50f));
				// measured from there: across and up in screen half-heights (a webcam sees about twice as far
				// across as the screen is high, at a normal distance), towards the screen from the face's size
				const float scale = 1.8f;
				Vector3 raw = new((s.X - _neutral.X) * scale, (s.Y - _neutral.Y) * scale, Math.Clamp((s.Z - _neutral.Z) / MathF.Max(0.03f, _neutral.Z), -0.6f, 0.8f));
				// one-euro filter, in the measurements' own time: heavy smoothing when the head is still (the face
				// box jitters by a few pixels), lighter as it moves faster, so moves aren't left behind
				float speed = _speed;
				float cutoff = 1.2f + 6f * speed;
				float alpha = 1f / (1f + 1f / (2f * MathF.PI * cutoff * ds));
				Vector3 prev = _filt;
				_filt += (raw - _filt) * alpha;
				Vector3 v = (_filt - prev) / ds;
				v.Z = 0f;
				_vel = Vector3.Lerp(_vel, v, 0.5f);
				_speed += (new Vector2(_vel.X, _vel.Y).Length() - _speed) * 0.5f;
				// Nearer and further come from the size of the face box, which wobbles by several per cent from
				// frame to frame even when the head is still. So: its own, much slower filter, then a dead zone -
				// small changes do nothing at all - and past it, a firm response, so a real lean in or back is
				// clearly seen.
				float za = 1f / (1f + 1f / (2f * MathF.PI * (0.45f + 2.5f * MathF.Min(MathF.Abs(raw.Z - _zf), 0.4f)) * ds));
				_zf += (raw.Z - _zf) * za;
				const float dead = 0.09f, gain = 1.7f;
				float zOut = MathF.Sign(_zf) * MathF.Max(MathF.Abs(_zf) - dead, 0f) * gain;
				// (eased in from the edge of the dead zone, not a kink)
				float edge = MathF.Abs(_zf) - dead;
				if (edge > 0f && edge < 0.05f) zOut *= edge / 0.05f;
				_filt.Z = Math.Clamp(zOut, -0.8f, 0.9f);
			}
			// between measurements, carry on along the way the head was going, so the picture moves every frame
			// instead of stepping with the camera - and a little further, to make up for the time the camera and
			// the face finder take (the picture otherwise trails the head by a tenth of a second or so)
			float ahead = (float)Math.Clamp(now - st + 0.07, 0.0, 0.2);
			target = _filt + _vel * ahead;
		}
		else
		{
			// nobody there: after a moment, glide back to the straight-on view
			_lostFor += dt;
			target = _lostFor > 0.8 ? Vector3.Zero : _pos;
			if (_lostFor > 0.8) { _filt = Vector3.Zero; _vel = Vector3.Zero; _zf = 0f; }
			if (_lostFor > 30) _neutralSet = false;
		}
		// the camera itself follows on a critically damped spring: no steps, no overshoot, smooth starts and stops
		float w = fresh ? 16f : 2.5f;
		int n = Math.Max(1, (int)MathF.Ceiling(dt / 0.004f));
		float h = dt / n;
		for (int i = 0; i < n; i++)
		{
			Vector3 acc = (target - _pos) * (w * w) - _posVel * (2f * w);
			_posVel += acc * h;
			_pos += _posVel * h;
		}
		Head = _pos;
	}

	private Vector3 _filt, _vel, _pos, _posVel;
	private float _speed, _zf;
	private double _lastSampleT;

	public void Dispose()
	{
		if (_disposed) return;
		_disposed = true;
		var reader = _reader; var cap = _capture; var faces = _faces;
		_reader = null; _capture = null;
		// letting go of the camera can take a moment: not on the drawing thread
		Task.Run(async () =>
		{
			try
			{
				if (reader != null) { reader.FrameArrived -= OnFrame; await reader.StopAsync(); reader.Dispose(); }
			}
			catch { }
			try { cap?.Dispose(); } catch { }
		});
	}
}

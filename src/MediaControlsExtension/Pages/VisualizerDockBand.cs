// ------------------------------------------------------------
//
// Copyright (c) Jiří Polášek. All rights reserved.
//
// ------------------------------------------------------------

// HACK: throwaway Tier-1 visualizer spike. Peak meter only (no audio capture),
// pseudo-spectrum rendered as block glyphs into a dock item title.

using System.Runtime.InteropServices;

using JPSoftworks.MediaControlsExtension.Interop;

namespace JPSoftworks.MediaControlsExtension.Pages;

internal sealed partial class VisualizerDockBand : WrappedDockItem, IDisposable
{
    private const int BarCount = 10;
    private const double FrameIntervalMilliseconds = 66;

    // Rough spectral silhouette: bass-heavy left, rolling off to the right.
    private static readonly float[] BarWeights =
        [0.60f, 0.80f, 0.95f, 1.00f, 0.92f, 0.82f, 0.70f, 0.58f, 0.48f, 0.40f];

    private readonly ListItem _visualizerItem;
    private readonly System.Timers.Timer _timer;
    private readonly float[] _levels = new float[BarCount];
    private readonly float[] _flutter = new float[BarCount];
    private readonly char[] _frame = new char[BarCount];
    private string _lastFrame = string.Empty;
    private nint _meter;
    private int _disposeState;

    public VisualizerDockBand()
        : this(new ListItem(new NoOpCommand())
        {
            Title = new string('▁', BarCount),
            Subtitle = string.Empty,
            Icon = new IconInfo(string.Empty),
        })
    {
    }

    private VisualizerDockBand(ListItem visualizerItem)
        : base([visualizerItem], "jpsoftworks.cmdpal.mediacontrols.visualizer.hack", "Visualizer")
    {
        this._visualizerItem = visualizerItem;

        // HACK: runs unconditionally at ~15 fps while the extension is alive;
        // no visibility tracking, no idle throttle.
        this._timer = new(FrameIntervalMilliseconds) { AutoReset = true };
        this._timer.Elapsed += (_, _) => this.RenderFrame();
        this._timer.Start();
    }

    private void RenderFrame()
    {
        if (Volatile.Read(ref this._disposeState) != 0)
        {
            return;
        }

        var peak = this.ReadPeak();
        var loudness = MathF.Sqrt(Math.Clamp(peak, 0f, 1f));

        for (var i = 0; i < BarCount; i++)
        {
            this._flutter[i] = (this._flutter[i] * 0.7f) + (Random.Shared.NextSingle() * 0.3f);
            var target = Math.Clamp(loudness * BarWeights[i] * (0.65f + (0.7f * this._flutter[i])), 0f, 1f);
            this._levels[i] = target > this._levels[i] ? target : this._levels[i] * 0.72f;
            this._frame[i] = (char)(0x2581 + (int)(this._levels[i] * 7.99f));
        }

        var frame = new string(this._frame);
        if (!string.Equals(frame, this._lastFrame, StringComparison.Ordinal))
        {
            this._lastFrame = frame;
            this._visualizerItem.Title = frame;
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref this._disposeState, 1) != 0)
        {
            return;
        }

        this._timer.Stop();
        this._timer.Dispose();
        var meter = Interlocked.Exchange(ref this._meter, 0);
        AudioMeterNative.Release(meter);
    }

    private float ReadPeak()
    {
        try
        {
            if (this._meter == 0)
            {
                this._meter = AudioMeterNative.OpenDefaultPlaybackMeter();
            }

            return AudioMeterNative.GetPeakValue(this._meter);
        }
        catch (COMException)
        {
            // Default device changed or endpoint went away; rebind on the next tick.
            var meter = Interlocked.Exchange(ref this._meter, 0);
            AudioMeterNative.Release(meter);
            return 0f;
        }
    }

    private static unsafe partial class AudioMeterNative
    {
        private const uint ClsContextAll = 0x17;
        private const int GetDefaultAudioEndpointSlot = 4;
        private const int ActivateSlot = 3;
        private const int GetPeakValueSlot = 3;
        private const int ReleaseSlot = 2;

        private static readonly Guid MMDeviceEnumeratorClassId = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
        private static readonly Guid MMDeviceEnumeratorInterfaceId = new("A95664D2-9614-4F35-A746-DE8DB63617E6");
        private static readonly Guid AudioMeterInformationInterfaceId = new("C02216F6-8C67-4B5B-9D00-D008E73E0064");

        public static nint OpenDefaultPlaybackMeter()
        {
            nint enumerator = 0;
            nint device = 0;
            nint meter = 0;
            try
            {
                Marshal.ThrowExceptionForHR(CoCreateInstance(
                    MMDeviceEnumeratorClassId,
                    0,
                    ClsContextAll,
                    MMDeviceEnumeratorInterfaceId,
                    out enumerator));

                var getDefaultAudioEndpoint = (delegate* unmanaged[Stdcall]<nint, EDataFlow, ERole, nint*, int>)GetMethod(enumerator, GetDefaultAudioEndpointSlot);
                Marshal.ThrowExceptionForHR(getDefaultAudioEndpoint(enumerator, EDataFlow.Render, ERole.Multimedia, &device));

                var activate = (delegate* unmanaged[Stdcall]<nint, Guid*, uint, nint, nint*, int>)GetMethod(device, ActivateSlot);
                var interfaceId = AudioMeterInformationInterfaceId;
                Marshal.ThrowExceptionForHR(activate(device, &interfaceId, ClsContextAll, 0, &meter));

                var result = meter;
                meter = 0;
                return result;
            }
            finally
            {
                Release(meter);
                Release(device);
                Release(enumerator);
            }
        }

        public static float GetPeakValue(nint meter)
        {
            var peak = 0f;
            var getPeakValue = (delegate* unmanaged[Stdcall]<nint, float*, int>)GetMethod(meter, GetPeakValueSlot);
            Marshal.ThrowExceptionForHR(getPeakValue(meter, &peak));
            return peak;
        }

        public static void Release(nint instance)
        {
            if (instance == 0)
            {
                return;
            }

            var release = (delegate* unmanaged[Stdcall]<nint, uint>)GetMethod(instance, ReleaseSlot);
            _ = release(instance);
        }

        private static nint GetMethod(nint instance, int slot)
        {
            return (*(nint**)instance)[slot];
        }

        [LibraryImport("ole32.dll")]
        private static partial int CoCreateInstance(
            in Guid classId,
            nint outer,
            uint classContext,
            in Guid interfaceId,
            out nint instance);
    }
}

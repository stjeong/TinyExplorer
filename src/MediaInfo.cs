using System.Globalization;
using System.Runtime.InteropServices;

namespace TinyExplorer;

// Duration and codecs of a video or audio file. The Windows property system, the source of File Explorer's details,
// gives the duration and bit rate; Media Foundation names the codecs, which the properties leave out for some
// containers (MKV, WebM, TS). Formats Windows cannot read, such as FLV, give nothing.
internal static class MediaInfo
{
    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".m4v", ".mov", ".mkv", ".webm", ".avi", ".wmv", ".asf", ".mpg", ".mpeg", ".m2ts", ".mts", ".ts", ".vob",
        ".flv", ".3gp", ".3g2", ".ogv",
        ".mp3", ".m4a", ".m4b", ".aac", ".wav", ".wma", ".flac", ".ogg", ".oga", ".opus", ".aif", ".aiff", ".amr", ".ac3",
        ".ec3", ".mka", ".mp2"
    };

    // Reading a file kept in the cloud would download it.
    private const FileAttributes NotOnThisPc = FileAttributes.Offline | (FileAttributes)0x00440000; // RECALL_ON_OPEN, RECALL_ON_DATA_ACCESS

    internal static bool IsMedia(FileInfo file)
    {
        try
        {
            return Extensions.Contains(file.Extension) && (file.Attributes & NotOnThisPc) == 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    // Null when Windows knows none of it. Opens the file, so call it off the UI thread.
    internal static string? Read(string path)
    {
        IPropertyStore? store = null;
        try
        {
            Guid id = typeof(IPropertyStore).GUID;
            if (SHGetPropertyStoreFromParsingName(path, 0, 0 /* GPS_DEFAULT */, in id, out store) < 0 || store is null)
                return null;
            return Describe(store, ReadStreams(path), OggAudioCodec(path));
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException)
        {
            return null;
        }
        finally
        {
            if (store is not null)
                Marshal.ReleaseComObject(store);
        }
    }

    private static string? Describe(IPropertyStore store, Streams streams, string? oggCodec)
    {
        var parts = new List<string>();
        if (ReadNumber(store, Audio(3)) is { } ticks and > 0)
            parts.Add($"재생 시간 {FormatDuration(TimeSpan.FromTicks(ticks))}");

        string? videoCodec = streams.VideoCodec;
        videoCodec ??= ReadNumber(store, Video(44)) is { } code and > 0 ? VideoCodec((uint)code) : null;
        videoCodec ??= ReadText(store, Video(10)) is { } compression ? VideoCodec(compression) : null;
        long? width = ReadNumber(store, Video(3)) ?? streams.Width;
        long? height = ReadNumber(store, Video(4)) ?? streams.Height;
        if (videoCodec is not null || width > 0)
        {
            var video = new List<string> { "영상" };
            if (videoCodec is not null)
                video.Add(videoCodec);
            if (width > 0 && height > 0)
                video.Add($"{width}×{height}");
            // Frames per 1000 seconds. Media Foundation has a rate for MKV and WebM too, but a wrong one.
            if (ReadNumber(store, Video(6)) is { } rate and > 0)
                video.Add((rate / 1000.0).ToString("0.##", CultureInfo.InvariantCulture) + "fps");
            parts.Add(string.Join(' ', video));
        }

        string? audioCodec = oggCodec ?? streams.AudioCodec;
        audioCodec ??= ReadText(store, Audio(2)) is { } format ? AudioCodec(format) : null;
        long? sampleRate = ReadNumber(store, Audio(5)) ?? streams.SampleRate;
        if (audioCodec is not null || sampleRate > 0)
        {
            var audio = new List<string> { "오디오" };
            if (audioCodec is not null)
                audio.Add(audioCodec);
            if (sampleRate > 0)
                audio.Add((sampleRate.Value / 1000.0).ToString("0.###", CultureInfo.InvariantCulture) + "kHz");
            if ((ReadNumber(store, Audio(7)) ?? streams.Channels) is { } channels and > 0)
                audio.Add($"{channels}ch");
            // For Ogg the property is the rate of the decoded sound.
            if (oggCodec is null && ReadNumber(store, Audio(4)) is { } bits and >= 1000)
                audio.Add($"{Math.Round(bits / 1000.0):0}kbps");
            parts.Add(string.Join(' ', audio));
        }
        return parts.Count > 0 ? string.Join("  ·  ", parts) : null;
    }

    // The first video and the first audio stream; what is not known is null.
    private sealed class Streams
    {
        internal string? VideoCodec, AudioCodec;
        internal long? Width, Height, SampleRate, Channels;
    }

    private static readonly Lazy<bool> MediaFoundationReady = new(() => MFStartup(0x00020070, 1 /* MFSTARTUP_LITE */) >= 0);

    private static Streams ReadStreams(string path)
    {
        var streams = new Streams();
        IMFSourceReader? reader = null;
        try
        {
            if (!MediaFoundationReady.Value || MFCreateSourceReaderFromURL(path, 0, out reader) < 0 || reader is null)
                return streams;
            bool hasVideo = false, hasAudio = false;
            for (uint index = 0; reader.GetNativeMediaType(index, 0, out IMFAttributes? type) >= 0 && type is not null; index++)
            {
                try
                {
                    if (type.GetGUID(in MajorType, out Guid major) < 0 || type.GetGUID(in Subtype, out Guid subtype) < 0)
                        continue;
                    if (major == VideoStream && !hasVideo)
                    {
                        hasVideo = true;
                        streams.VideoCodec = VideoCodec(subtype.ToString());
                        if (type.GetUINT64(in FrameSize, out ulong size) >= 0)
                            (streams.Width, streams.Height) = ((long)(size >> 32), (uint)size);
                    }
                    else if (major == AudioStream && !hasAudio)
                    {
                        hasAudio = true;
                        streams.AudioCodec = AudioCodec(subtype.ToString());
                        if (type.GetUINT32(in SamplesPerSecond, out uint samples) >= 0)
                            streams.SampleRate = samples;
                        if (type.GetUINT32(in ChannelCount, out uint channels) >= 0)
                            streams.Channels = channels;
                    }
                }
                finally
                {
                    Marshal.ReleaseComObject(type);
                }
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or DllNotFoundException)
        {
            // Windows N editions come without Media Foundation.
        }
        finally
        {
            if (reader is not null)
                Marshal.ReleaseComObject(reader);
        }
        return streams;
    }

    // Windows reports the sound of an Ogg file as already decoded (PCM); its first pages name the codec.
    private static string? OggAudioCodec(string path)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            byte[] buffer = new byte[4096];
            ReadOnlySpan<byte> head = buffer.AsSpan(0, file.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false));
            if (!head.StartsWith("OggS"u8))
                return null;
            return head.IndexOf("\u0001vorbis"u8) >= 0 ? "Vorbis"
                : head.IndexOf("OpusHead"u8) >= 0 ? "Opus"
                : head.IndexOf("FLAC"u8) >= 0 ? "FLAC"
                : head.IndexOf("Speex   "u8) >= 0 ? "Speex" : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string FormatDuration(TimeSpan duration)
    {
        // Under ten seconds a whole number says too little: a sound effect would read 0:00.
        if (duration < TimeSpan.FromSeconds(10))
            return duration.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture) + "초";
        duration = TimeSpan.FromSeconds(Math.Round(duration.TotalSeconds));
        return duration.TotalHours >= 1
            ? $"{(int)duration.TotalHours}:{duration.Minutes:00}:{duration.Seconds:00}"
            : $"{duration.Minutes}:{duration.Seconds:00}";
    }

    // Media subtypes are GUIDs whose first four bytes hold a FOURCC or a wave format tag; the rest is this base.
    private static readonly Guid SubtypeBase = new("00000000-0000-0010-8000-00AA00389B71");

    private static uint? SubtypeCode(Guid subtype)
    {
        byte[] bytes = subtype.ToByteArray();
        return bytes.AsSpan(4).SequenceEqual(SubtypeBase.ToByteArray().AsSpan(4)) ? BitConverter.ToUInt32(bytes) : null;
    }

    private static string? VideoCodec(string compression)
    {
        if (!Guid.TryParse(compression, out Guid subtype))
            return compression.Trim() is { Length: > 0 } name ? name : null;
        if (subtype == new Guid("E06D8026-DB46-11CF-B4D1-00805F6CBBEA"))
            return "MPEG-2";
        if (subtype == new Guid("3F40F4F0-5622-4FF8-B6D8-A17A584BEE5E")) // MFVideoFormat_H264_ES
            return "H.264 (AVC)";
        return SubtypeCode(subtype) is { } code ? VideoCodec(code) : null;
    }

    private static string? VideoCodec(uint code)
    {
        string fourCc = new([.. BitConverter.GetBytes(code).Select(value => (char)value)]);
        if (fourCc.Any(letter => letter is < ' ' or > '~'))
            return null;
        fourCc = fourCc.Trim();
        return fourCc.ToUpperInvariant() switch
        {
            "H264" or "AVC1" or "AVC3" or "X264" or "DAVC" => "H.264 (AVC)",
            "HEVC" or "HVC1" or "HEV1" or "H265" or "HEVS" => "H.265 (HEVC)",
            "AV01" => "AV1",
            "VP80" => "VP8",
            "VP90" or "VP09" => "VP9",
            "MP4V" or "FMP4" or "M4S2" or "MP4S" => "MPEG-4",
            "XVID" => "Xvid",
            "DIVX" or "DX50" => "DivX",
            "MPG1" or "MPEG" => "MPEG-1",
            "MPG2" => "MPEG-2",
            "WMV1" or "WMV2" or "WMV3" => fourCc.ToUpperInvariant(),
            "WVC1" => "VC-1",
            "MJPG" => "Motion JPEG",
            "H263" or "S263" => "H.263",
            "THEO" => "Theora",
            "" => null,
            _ => fourCc
        };
    }

    private static string? AudioCodec(string format)
    {
        if (!Guid.TryParse(format, out Guid subtype))
            return format.Trim() is { Length: > 0 } name ? name : null;
        if (subtype == new Guid("E06D802C-DB46-11CF-B4D1-00805F6CBBEA"))
            return "AC-3";
        if (subtype == new Guid("A7FB87AF-2D02-42FB-A4D4-05CD93843BDD"))
            return "E-AC-3";
        if (subtype == new Guid("8D2FD10B-5841-4A6B-8905-588FEC1ADED9"))
            return "Vorbis";
        if (subtype == new Guid("616C6163-767A-494D-B478-F29D25DC9037")) // MFAudioFormat_ALAC's older form
            return "ALAC";
        if (SubtypeCode(subtype) is not { } tag)
            return null;
        return tag switch
        {
            0x0001 => "PCM",
            0x0002 or 0x0011 => "ADPCM",
            0x0003 => "PCM (float)",
            0x0006 or 0x0007 => "G.711",
            0x0050 => "MPEG Audio",
            0x0055 => "MP3",
            0x0092 or 0x2000 => "AC-3",
            0x00FF or 0x1600 or 0x1601 or 0x1610 => "AAC",
            0x0160 or 0x0161 => "WMA",
            0x0162 => "WMA Pro",
            0x0163 => "WMA Lossless",
            0x2001 => "DTS",
            0x566F => "Vorbis",
            0x6C61 => "ALAC",
            0x704F => "Opus",
            0x7361 or 0x7362 or 0x7363 => "AMR",
            0xF1AC => "FLAC",
            _ => $"0x{tag:X4}"
        };
    }

    // System.Audio.* (and System.Media.Duration) and System.Video.* properties.
    private static PropertyKey Audio(uint id) => new(new Guid("64440490-4C8B-11D1-8B70-080036B11A03"), id);
    private static PropertyKey Video(uint id) => new(new Guid("64440491-4C8B-11D1-8B70-080036B11A03"), id);

    private static long? ReadNumber(IPropertyStore store, PropertyKey key)
    {
        if (store.GetValue(in key, out PropVariant value) < 0)
            return null;
        try
        {
            return value.Type switch
            {
                19 or 23 => (uint)value.Number, // VT_UI4, VT_UINT
                20 or 21 => value.Number, // VT_I8, VT_UI8
                _ => null
            };
        }
        finally
        {
            PropVariantClear(ref value);
        }
    }

    private static string? ReadText(IPropertyStore store, PropertyKey key)
    {
        if (store.GetValue(in key, out PropVariant value) < 0)
            return null;
        try
        {
            return value.Type == 31 ? Marshal.PtrToStringUni((nint)value.Number) : null; // VT_LPWSTR
        }
        finally
        {
            PropVariantClear(ref value);
        }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private readonly struct PropertyKey(Guid format, uint id)
    {
        private readonly Guid format = format;
        private readonly uint id = id;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PropVariant
    {
        public ushort Type, Reserved1, Reserved2, Reserved3;
        public long Number; // also the pointer of a string
        public nint Rest;
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        void GetCount();
        void GetAt();
        [PreserveSig]
        int GetValue(in PropertyKey key, out PropVariant value);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHGetPropertyStoreFromParsingName(string path, nint bindContext, uint flags, in Guid iid,
        out IPropertyStore? store);

    private static readonly Guid MajorType = new("48EBA18E-F8C9-4687-BF11-0A74C9F96A8F");
    private static readonly Guid Subtype = new("F7E34C9A-42E8-4714-B74B-CB29D72C35E5");
    private static readonly Guid FrameSize = new("1652C33D-D6B2-4012-B834-72030849A37D");
    private static readonly Guid SamplesPerSecond = new("5FAEEAE7-0290-4C31-9E8A-C534F68D9DBA");
    private static readonly Guid ChannelCount = new("37E48BF5-645E-4C5B-89DE-ADA9E29B696A");
    private static readonly Guid VideoStream = new("73646976-0000-0010-8000-00AA00389B71");
    private static readonly Guid AudioStream = new("73647561-0000-0010-8000-00AA00389B71");

    // Unused members of both preserve the Windows COM vtable slots.
    [ComImport, Guid("70AE66F2-C809-4E4F-8915-BDCB406B7993"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMFSourceReader
    {
        void GetStreamSelection();
        void SetStreamSelection();
        [PreserveSig]
        int GetNativeMediaType(uint stream, uint index, out IMFAttributes? type);
    }

    [ComImport, Guid("2CD2D921-C447-44A7-A13C-4ADABFC247E3"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMFAttributes
    {
        void GetItem();
        void GetItemType();
        void CompareItem();
        void Compare();
        [PreserveSig]
        int GetUINT32(in Guid key, out uint value);
        [PreserveSig]
        int GetUINT64(in Guid key, out ulong value);
        void GetDouble();
        [PreserveSig]
        int GetGUID(in Guid key, out Guid value);
    }

    [DllImport("mfplat.dll", ExactSpelling = true)]
    private static extern int MFStartup(uint version, uint flags);

    [DllImport("mfreadwrite.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int MFCreateSourceReaderFromURL(string url, nint attributes, out IMFSourceReader? reader);

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int PropVariantClear(ref PropVariant value);
}

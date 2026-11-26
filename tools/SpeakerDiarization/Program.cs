using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

// Layouts match the sherpa-onnx v1.12.20 C API (win-x64).
internal static class Program
{
    private const string Lib = "sherpa-onnx-c-api.dll";
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
    private struct Model { public string Path; public int Threads, Debug; public string Provider; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Config
    {
        public Model Segmentation, Embedding;
        public int Clusters;
        public float Threshold, MinDurationOn, MinDurationOff;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct Segment { public float Start, End; public int Speaker; }

    [DllImport(Lib)] private static extern IntPtr SherpaOnnxCreateOfflineSpeakerDiarization(ref Config config);
    [DllImport(Lib)] private static extern void SherpaOnnxDestroyOfflineSpeakerDiarization(IntPtr engine);
    [DllImport(Lib)] private static extern IntPtr SherpaOnnxOfflineSpeakerDiarizationProcess(IntPtr engine, [In] float[] samples, int count);
    [DllImport(Lib)] private static extern void SherpaOnnxOfflineSpeakerDiarizationDestroyResult(IntPtr result);
    [DllImport(Lib)] private static extern int SherpaOnnxOfflineSpeakerDiarizationResultGetNumSegments(IntPtr result);
    [DllImport(Lib)] private static extern IntPtr SherpaOnnxOfflineSpeakerDiarizationResultSortByStartTime(IntPtr result);
    [DllImport(Lib)] private static extern void SherpaOnnxOfflineSpeakerDiarizationDestroySegment(IntPtr segments);

    private static float[] ReadSamples(string path)
    {
        using (var r = new BinaryReader(File.OpenRead(path)))
        {
            if (r.ReadUInt32() != 0x46464952) throw new InvalidDataException("RIFF header missing.");
            r.ReadUInt32();
            if (r.ReadUInt32() != 0x45564157) throw new InvalidDataException("WAVE header missing.");
            bool pcm = false;
            while (r.BaseStream.Position + 8 <= r.BaseStream.Length)
            {
                uint id = r.ReadUInt32(), size = r.ReadUInt32();
                long end = r.BaseStream.Position + size;
                if (end > r.BaseStream.Length) throw new InvalidDataException("Incomplete WAV chunk.");
                if (id == 0x20746d66 && size >= 16)
                {
                    pcm = r.ReadUInt16() == 1 && r.ReadUInt16() == 1 && r.ReadUInt32() == 16000
                        && r.ReadUInt32() == 32000 && r.ReadUInt16() == 2 && r.ReadUInt16() == 16;
                }
                if (id == 0x61746164)
                {
                    if (!pcm || size % 2 != 0) throw new InvalidDataException("Expected 16 kHz mono PCM16 WAV.");
                    var samples = new float[size / 2];
                    var bytes = new byte[65536];
                    int offset = 0;
                    while (offset < samples.Length)
                    {
                        int count = Math.Min(bytes.Length / 2, samples.Length - offset);
                        int read = r.Read(bytes, 0, 2 * count);
                        if (read != 2 * count) throw new EndOfStreamException();
                        for (int i = 0; i < count; i++)
                            samples[offset++] = (short)(bytes[2*i] | bytes[2*i+1] << 8) / 32768f;
                    }
                    return samples;
                }
                r.BaseStream.Position = end + (size & 1);
            }
        }
        throw new InvalidDataException("WAV data missing.");
    }

    private static string Infer(float[] samples, int speakerCount, out int audibleSpeakers)
    {
        audibleSpeakers = 0;
        var config = new Config {
            Segmentation = new Model {Path = "segmentation.onnx", Threads = 2, Provider = "cpu"},
            Embedding = new Model {Path = "embedding.onnx", Threads = 2, Provider = "cpu"},
            Clusters = speakerCount, Threshold = 0.8f, MinDurationOn = 0.3f, MinDurationOff = 0.5f
        };
        var engine = SherpaOnnxCreateOfflineSpeakerDiarization(ref config);
        if (engine == IntPtr.Zero) throw new InvalidOperationException("Speaker models could not be loaded.");
        IntPtr result = IntPtr.Zero, segments = IntPtr.Zero;
        try
        {
            var json = new StringBuilder("{\"version\":1,\"turns\":[");
            if (samples.Length == 0) return json.Append("]}").ToString();
            result = SherpaOnnxOfflineSpeakerDiarizationProcess(engine, samples, samples.Length);
            if (result == IntPtr.Zero) throw new InvalidOperationException("Diarization failed.");
            int count = SherpaOnnxOfflineSpeakerDiarizationResultGetNumSegments(result);
            if (count > 0) segments = SherpaOnnxOfflineSpeakerDiarizationResultSortByStartTime(result);
            var labels = new Dictionary<int, int>();
            int stride = Marshal.SizeOf(typeof(Segment));
            for (int i = 0; i < count; i++)
            {
                var segment = (Segment)Marshal.PtrToStructure(IntPtr.Add(segments, checked(i * stride)), typeof(Segment));
                float end = Math.Min(segment.End, samples.Length / 16000f);
                if (end <= segment.Start) continue;
                if (!labels.ContainsKey(segment.Speaker)) labels.Add(segment.Speaker, labels.Count + 1);
                if (json[json.Length - 1] != '[') json.Append(',');
                json.AppendFormat(CultureInfo.InvariantCulture, "{{\"speaker\":{0},\"start\":{1:R},\"end\":{2:R}",
                    labels[segment.Speaker], segment.Start, end).Append('}');
            }
            audibleSpeakers = labels.Count;
            return json.Append("]}").ToString();
        }
        finally
        {
            if (segments != IntPtr.Zero) SherpaOnnxOfflineSpeakerDiarizationDestroySegment(segments);
            if (result != IntPtr.Zero) SherpaOnnxOfflineSpeakerDiarizationDestroyResult(result);
            SherpaOnnxDestroyOfflineSpeakerDiarization(engine);
        }
    }

    private static int Main(string[] args)
    {
        try
        {
            if (args.Length != 2 && args.Length != 3)
                throw new ArgumentException("Usage: SpeakerDiarization.exe mono16k.wav new-output.json [speaker-count]");
            int speakerCount = -1;
            if (args.Length == 3 && (!int.TryParse(args[2], NumberStyles.None, CultureInfo.InvariantCulture, out speakerCount)
                || speakerCount < 1 || speakerCount > 32))
                throw new ArgumentException("Speaker count must be between 1 and 32.");
            string input = Path.GetFullPath(args[0]), output = Path.GetFullPath(args[1]);
            Directory.SetCurrentDirectory(AppDomain.CurrentDomain.BaseDirectory);
            var samples = ReadSamples(input);
            int observed;
            string json = Infer(samples, speakerCount, out observed);
            // Native clustering precedes the final activity filter. Some clusters produce no
            // audible turns. Allow one finer split and only use it if the emitted count matches.
            if (speakerCount > 1 && observed > 0 && observed < speakerCount)
            {
                int revisedCount;
                string revised = Infer(samples, speakerCount + 2, out revisedCount);
                if (revisedCount == speakerCount) json = revised;
            }
            string temp = output + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temp, json, new UTF8Encoding(false));
                File.Move(temp, output);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
            return 0;
        }
        catch (Exception e) { Console.Error.WriteLine(e.Message); return 1; }
    }
}

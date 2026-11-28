using System.Buffers.Binary;
using System.Text;

namespace BiliNative.Subtitles.Recognition;

/// <summary>Generated silence used by connection tests, so that a test never uploads media audio.</summary>
public static class SilentClip
{
    private const int SampleRate = 16000;

    /// <summary>16 kHz mono 16-bit PCM WAV of <paramref name="seconds"/> of silence.</summary>
    public static AudioClip Create(double seconds = 1)
    {
        var dataLength = (int)(SampleRate * seconds) * 2;
        var wav = new byte[44 + dataLength];
        var span = wav.AsSpan();
        Encoding.ASCII.GetBytes("RIFF", span);
        BinaryPrimitives.WriteInt32LittleEndian(span[4..], 36 + dataLength);
        Encoding.ASCII.GetBytes("WAVEfmt ", span[8..]);
        BinaryPrimitives.WriteInt32LittleEndian(span[16..], 16);
        BinaryPrimitives.WriteInt16LittleEndian(span[20..], 1);
        BinaryPrimitives.WriteInt16LittleEndian(span[22..], 1);
        BinaryPrimitives.WriteInt32LittleEndian(span[24..], SampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(span[28..], SampleRate * 2);
        BinaryPrimitives.WriteInt16LittleEndian(span[32..], 2);
        BinaryPrimitives.WriteInt16LittleEndian(span[34..], 16);
        Encoding.ASCII.GetBytes("data", span[36..]);
        BinaryPrimitives.WriteInt32LittleEndian(span[40..], dataLength);
        return new AudioClip(wav, "silence.wav", "audio/wav", seconds);
    }
}

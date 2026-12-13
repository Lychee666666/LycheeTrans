using System;
using System.Windows.Media;

namespace SnapTrans.Services;

public static class SpeechService
{
    private static readonly MediaPlayer _player = new();

    /// <summary>
    /// Play real human pronunciation audio (type=2 US English, type=1 UK English).
    /// </summary>
    public static void Speak(string word, bool uk = false)
    {
        if (string.IsNullOrWhiteSpace(word)) return;
        try
        {
            int type = uk ? 1 : 2;
            var url = $"https://dict.youdao.com/dictvoice?audio={Uri.EscapeDataString(word.Trim())}&type={type}";
            _player.Stop();
            _player.Open(new Uri(url));
            _player.Volume = 1.0;
            _player.Play();
        }
        catch { }
    }
}

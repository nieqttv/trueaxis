using System;
using System.IO;

namespace TrueAxis.Core;

/// <summary>A small rolling log in the data folder; the previous run's lines go to trueaxis.log.1 once it passes 512 KB.</summary>
public static class Log
{
    static readonly object Gate = new();

    public static void Write(string line)
    {
        try
        {
            lock (Gate)
            {
                var path = Paths.Log;
                var info = new FileInfo(path);
                if (info.Exists && info.Length > 512 * 1024)
                {
                    var old = path + ".1";
                    if (File.Exists(old)) File.Delete(old);
                    File.Move(path, old);
                }
                File.AppendAllText(path, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss ") + line + Environment.NewLine);
            }
        }
        catch { }
    }
}

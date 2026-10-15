using System;
using System.IO;
using TrueAxis.Core;

static class P
{
    static int Main(string[] args)
    {
        var bad = 0;
        foreach (var path in args)
        {
            var text = File.ReadAllText(path);
            var round = Json.Write(Json.Parse(text));
            var same = round == text || round == text.TrimEnd('\n');
            Console.WriteLine((same ? "same   " : "DIFFERS") + "  " + Path.GetFileName(path));
            if (!same)
            {
                bad++;
                for (var i = 0; i < Math.Min(text.Length, round.Length); i++)
                    if (text[i] != round[i]) { Console.WriteLine("  at " + i + ": file=" + text.Substring(i, Math.Min(40, text.Length - i)).Replace("\n", "\n") + " | ours=" + round.Substring(i, Math.Min(40, round.Length - i)).Replace("\n", "\n")); break; }
            }
        }
        return bad;
    }
}

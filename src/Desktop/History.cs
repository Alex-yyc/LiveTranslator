using System.Collections.ObjectModel;

namespace LiveTranslator;

internal sealed record Line(int Pid, long Start, string Source, string Language, string Original,
    string Chinese, bool Final, long End)
{
    public string Stamp => DateTimeOffset.FromUnixTimeMilliseconds(Start).LocalDateTime.ToString("HH:mm:ss");
    public string Name => Source + "   ·   " + (Language == "ja" ? "日文" : "英文");
}

internal sealed class History
{
    public ObservableCollection<Line> Lines { get; } = [];
    public const int Capacity = 100;

    public void Apply(Reply msg, string source)
    {
        int position = 0;
        while (position < Lines.Count && (Lines[position].Start < msg.Start ||
              (Lines[position].Start == msg.Start && Lines[position].Pid < msg.Pid))) position++;
        bool exists = position < Lines.Count && Lines[position].Start == msg.Start && Lines[position].Pid == msg.Pid;
        if (exists && Lines[position].Final) return;
        if (string.IsNullOrWhiteSpace(msg.Chinese))
        {
            if (exists && msg.Final) Lines.RemoveAt(position);
            return;
        }
        var line = new Line(msg.Pid,msg.Start,source,msg.Language,msg.Original,msg.Chinese,msg.Final,msg.End);
        if (exists) Lines[position]=line;
        else Lines.Insert(position,line);
        if (Lines.Count>Capacity) Lines.RemoveAt(0);
    }

    public void DiscardDrafts(int? source = null)
    {
        for (int i=Lines.Count-1; i>=0; i--)
            if (!Lines[i].Final && (source is null || Lines[i].Pid==source)) Lines.RemoveAt(i);
    }
}

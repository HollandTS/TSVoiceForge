using System.Text;

namespace TSVoiceForge.Formats;

/// <summary>
/// Line-preserving INI document. Reading merges repeated sections like the game does;
/// writing edits lines in place so comments and layout survive.
/// </summary>
public class IniFile
{
    public List<string> Lines { get; } = new();
    public string? Path { get; private set; }
    static readonly Encoding Enc = Encoding.Latin1;

    public static IniFile FromBytes(byte[] data, string? path = null)
    {
        var ini = new IniFile { Path = path };
        var text = Enc.GetString(data);
        if (text.Length > 0 && text[0] == '\uFEFF') text = text[1..];
        ini.Lines.AddRange(text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'));
        return ini;
    }

    public static IniFile Load(string path) => FromBytes(File.ReadAllBytes(path), path);

    public void Save(string? path = null)
    {
        path ??= Path ?? throw new InvalidOperationException("No path");
        // Drop a trailing empty line produced by Split so the file does not grow each save.
        var lines = Lines.ToList();
        while (lines.Count > 1 && lines[^1].Length == 0 && lines[^2].Length == 0) lines.RemoveAt(lines.Count - 1);
        File.WriteAllText(path, string.Join("\r\n", lines), Enc);
    }

    static string? SectionName(string line)
    {
        var t = line.Trim();
        if (t.StartsWith('['))
        {
            int e = t.IndexOf(']');
            if (e > 1) return t[1..e].Trim();
        }
        return null;
    }

    static bool ParseKV(string line, out string key, out string value)
    {
        key = value = "";
        var t = line.TrimStart();
        if (t.Length == 0 || t[0] == ';' || t[0] == '[') return false;
        int eq = t.IndexOf('=');
        if (eq <= 0) return false;
        key = t[..eq].Trim();
        value = t[(eq + 1)..];
        int sc = value.IndexOf(';');
        if (sc >= 0) value = value[..sc];
        value = value.Trim();
        return key.Length > 0;
    }

    /// <summary>Merged view: section -> ordered key/value (last value wins).</summary>
    public Dictionary<string, Dictionary<string, string>> Parse()
    {
        var result = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, string>? cur = null;
        foreach (var line in Lines)
        {
            var s = SectionName(line);
            if (s != null)
            {
                if (!result.TryGetValue(s, out cur)) result[s] = cur = new(StringComparer.OrdinalIgnoreCase);
                continue;
            }
            if (cur != null && ParseKV(line, out var k, out var v)) cur[k] = v;
        }
        return result;
    }

    /// <summary>Values of a list section (e.g. [InfantryTypes]) in file order.</summary>
    public List<string> ListValues(string section)
    {
        var list = new List<string>();
        string? cur = null;
        foreach (var line in Lines)
        {
            var s = SectionName(line);
            if (s != null) { cur = s; continue; }
            if (cur != null && cur.Equals(section, StringComparison.OrdinalIgnoreCase) && ParseKV(line, out _, out var v) && v.Length > 0)
                list.Add(v);
        }
        return list;
    }

    public bool HasSection(string section) => Lines.Any(l => SectionName(l)?.Equals(section, StringComparison.OrdinalIgnoreCase) == true);

    public bool HasKey(string section, string key)
    {
        string? cur = null;
        foreach (var line in Lines)
        {
            var s = SectionName(line);
            if (s != null) { cur = s; continue; }
            if (cur != null && cur.Equals(section, StringComparison.OrdinalIgnoreCase) && ParseKV(line, out var k, out _)
                && k.Equals(key, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    /// <summary>Sets a value, editing the last existing line for the key or adding one.</summary>
    public void Set(string section, string key, string value)
    {
        string? cur = null;
        int lastKeyLine = -1, lastSectionContentLine = -1;
        for (int i = 0; i < Lines.Count; i++)
        {
            var s = SectionName(Lines[i]);
            if (s != null) { cur = s; if (s.Equals(section, StringComparison.OrdinalIgnoreCase)) lastSectionContentLine = i; continue; }
            if (cur == null || !cur.Equals(section, StringComparison.OrdinalIgnoreCase)) continue;
            if (Lines[i].Trim().Length > 0) lastSectionContentLine = i;
            if (ParseKV(Lines[i], out var k, out _) && k.Equals(key, StringComparison.OrdinalIgnoreCase)) lastKeyLine = i;
        }
        if (lastKeyLine >= 0)
        {
            var line = Lines[lastKeyLine];
            int eq = line.IndexOf('=');
            string after = line[(eq + 1)..];
            int sc = after.IndexOf(';');
            string comment = sc >= 0 ? after[sc..] : "";
            Lines[lastKeyLine] = line[..(eq + 1)] + value + (comment.Length > 0 ? "\t" + comment : "");
            return;
        }
        if (lastSectionContentLine >= 0)
        {
            Lines.Insert(lastSectionContentLine + 1, $"{key}={value}");
            return;
        }
        if (Lines.Count > 0 && Lines[^1].Trim().Length > 0) Lines.Add("");
        Lines.Add($"[{section}]");
        Lines.Add($"{key}={value}");
        Lines.Add("");
    }

    /// <summary>Appends a value to a numbered list section such as [SoundList], returning the index used.</summary>
    public int AddListValue(string section, string value)
    {
        var existing = ListValues(section);
        if (existing.Any(v => v.Equals(value, StringComparison.OrdinalIgnoreCase))) return -1;
        // Find the largest numeric key that is below 999 (999 is the BOOP stub in TS).
        string? cur = null;
        int max = -1, lastLine = -1;
        for (int i = 0; i < Lines.Count; i++)
        {
            var s = SectionName(Lines[i]);
            if (s != null) { cur = s; continue; }
            if (cur == null || !cur.Equals(section, StringComparison.OrdinalIgnoreCase)) continue;
            if (ParseKV(Lines[i], out var k, out _))
            {
                if (int.TryParse(k, out var n) && n < 999) { if (n > max) max = n; lastLine = i; }
            }
        }
        int next = max + 1;
        string key = next.ToString("000");
        if (lastLine >= 0) Lines.Insert(lastLine + 1, $"{key}={value}");
        else Set(section, key, value);
        return next;
    }
}

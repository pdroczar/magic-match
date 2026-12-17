using System.Text;

namespace MagicMatch.Android;

/// <summary>
/// First messages for new matches, one per line in a text file (blank lines and lines starting with # are ignored).
/// <c>{{NAME}}</c> is replaced by the match's name. One line is picked at random per match.
/// The emulator can only type plain ASCII (<c>adb shell input text</c>), so emoji and other symbols are dropped.
/// </summary>
public sealed class Openers(IReadOnlyList<string> lines)
{
    public static string DefaultPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "magic-match", "openers.txt");

    public IReadOnlyList<string> Lines { get; } = lines.Select(Typeable).Where(l => l.Length > 0).ToList();

    public bool IsEmpty => Lines.Count == 0;

    public static Openers Load(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return new Openers([]);
        return Parse(File.ReadAllText(path));
    }

    public static Openers Parse(string text) =>
        new(text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith('#')).ToList());

    /// <summary>A random opener for <paramref name="name"/>, ready to type.</summary>
    public string For(string name, Random? random = null)
    {
        if (IsEmpty) throw new InvalidOperationException("No openers.");
        var line = Lines[(random ?? Random.Shared).Next(Lines.Count)];
        return Typeable(line.Replace("{{NAME}}", name.Trim()));
    }

    /// <summary>Plain ASCII the emulator can type: dashes and quotes straightened, emoji and other symbols dropped.</summary>
    public static string Typeable(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var c in text.Normalize(NormalizationForm.FormC))
        {
            var mapped = c switch
            {
                '—' or '–' => '-',
                '‘' or '’' => '\'',
                '“' or '”' => '"',
                ' ' or '\t' or '\r' or '\n' => ' ',
                _ => c,
            };
            if (mapped is >= ' ' and <= '~' && mapped != '%')
                sb.Append(mapped);
        }

        var collapsed = string.Join(' ', sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return collapsed.Trim();
    }

    /// <summary>The <c>input text</c> shell command that types <paramref name="text"/> (already <see cref="Typeable"/>).</summary>
    public static string InputTextCommand(string text)
    {
        var sb = new StringBuilder("input text '");
        foreach (var c in text)
        {
            if (c == ' ') sb.Append("%s");
            else if (c == '\'') sb.Append("'\\''");
            else sb.Append(c);
        }
        return sb.Append('\'').ToString();
    }
}

using System.Globalization;
using ToolGood.Words.Pinyin;
using Lunar;

namespace ChengShell.Core;

public static class AppNames
{
    static readonly Dictionary<string,string> names=new(StringComparer.OrdinalIgnoreCase)
    {
        ["explorer"]="文件资源管理器", ["wt"]="Windows 终端", ["WindowsTerminal"]="Windows 终端",
        ["et"]="WPS 表格", ["wps"]="WPS 文字", ["wpp"]="WPS 演示",
        ["Weixin"]="微信", ["WeChat"]="微信", ["QQ"]="QQ",
        ["SystemSettings"]="设置", ["notepad"]="记事本", ["calc"]="计算器", ["CalculatorApp"]="计算器",
        ["mspaint"]="画图", ["Taskmgr"]="任务管理器", ["cmd"]="命令提示符",
        ["ApplicationFrameHost"]="应用程序框架主机", ["conhost"]="控制台窗口主机",
        ["Codex"]="Codex", ["Antigravity"]="Antigravity"
    };
    public static string? Known(string name)=>names.GetValueOrDefault(name);
    internal static string[] Aliases(string label)=>names.Where(p=>p.Value.Equals(label,StringComparison.OrdinalIgnoreCase))
        .Select(p=>p.Key.ToLowerInvariant()).ToArray();
}

public record SearchKey(string Label)
{
    readonly string name=Label.ToLowerInvariant();
    readonly string[] aliases=AppNames.Aliases(Label);
    readonly (string Initials,string[] Pinyin)[] letters=Label.ToLowerInvariant()
        .Where(char.IsLetterOrDigit).Select(Choices).ToArray();
    public SearchKey(string label,string alias) : this(label)
    {
        if(!string.IsNullOrWhiteSpace(alias)) aliases=[..aliases,alias.ToLowerInvariant()];
    }
    static (string,string[]) Choices(char c)
    {
        if (c<0x3400 || c>0x9fff) return (c.ToString(),[]);
        var sounds=WordsHelper.GetAllPinyin(c,false)
            .Where(x=>!string.IsNullOrEmpty(x) && char.IsAsciiLetter(x[0]))
            .Select(x=>x.ToLowerInvariant()).Distinct().ToArray();
        return (new string(sounds.Select(x=>x[0]).Append(c).Distinct().ToArray()),sounds);
    }
    bool MatchPinyin(string q)
    {
        if(!q.All(char.IsAsciiLetterOrDigit) || !letters.Any(l=>l.Pinyin.Length>0)) return false;
        // Track reachable query offsets instead of materializing every polyphonic combination.
        HashSet<int> active=[],next=[];
        foreach(var letter in letters)
        {
            active.Add(0);
            next.Clear();
            foreach(int at in active)
            {
                if(letter.Pinyin.Length==0 && letter.Initials[0]==q[at]) next.Add(at+1);
                foreach(string sound in letter.Pinyin)
                {
                    var tail=q.AsSpan(at);
                    if(sound.AsSpan().StartsWith(tail)) return true;
                    if(tail.StartsWith(sound)) next.Add(at+sound.Length);
                }
            }
            if(next.Contains(q.Length)) return true;
            (active,next)=(next,active);
        }
        return false;
    }
    bool Match(string q,int start)
    {
        if(start+q.Length>letters.Length) return false;
        for(int i=0;i<q.Length;i++) if(!letters[start+i].Initials.Contains(q[i])) return false;
        return true;
    }
    public int CommandScore(string action,string query)
    {
        int score=Score(query);
        // Only full labels (1000) or exact aliases (950) may trigger these actions.
        return (action is "restore" or "reload") && score<950 ? 0 : score;
    }
    public int Score(string query)
    {
        var q=query.Trim().ToLowerInvariant();
        if (q.Length==0) return 1;
        if (q==name) return 1000;
        if (aliases.Contains(q)) return 950;
        if (name.StartsWith(q,StringComparison.Ordinal)) return 800;
        if (Match(q,0)) return 700;
        if (aliases.Any(a=>a.StartsWith(q,StringComparison.Ordinal))) return 650;
        if (name.Contains(q)) return 600;
        for(int i=1;i<=letters.Length-q.Length;i++) if(Match(q,i)) return 600;
        if (MatchPinyin(q)) return 550;
        int j=0;
        for(int i=0;i<letters.Length;i++)
            if(letters[i].Initials.Contains(q[j]) && ++j==q.Length) return Math.Max(1,499-i+j);
        return Fuzzy(name,q);
    }
    static int Fuzzy(string value,string q)
    {
        int pos=0, skips=0;
        foreach (char c in q)
        {
            int next=value.IndexOf(c,pos);
            if (next<0) return 0;
            skips+=next-pos;
            pos=next+1;
        }
        return Math.Max(1,500-skips);
    }
}

public static class CalendarInfo
{
    public static object Today() => Read(DateTime.Today);
    public static DayInfo Read(DateTime date)
    {
        var l=Solar.FromDate(date).Lunar;
        return new(l.MonthInChinese+"月"+l.DayInChinese,l.JieQi,string.Join(" · ",l.Festivals));
    }
}
public record DayInfo(string Lunar,string Term,string Festival);

public sealed class Arithmetic
{
    readonly string text;
    int i;
    Arithmetic(string expression) => text=expression;
    public static string? Try(string input)
    {
        if (input.Length is 0 or >128 || !input.Any(char.IsAsciiDigit)) return null;
        try
        {
            var p=new Arithmetic(input.Replace('×','*').Replace('÷','/'));
            var result=p.Expression();
            return p.Peek=='\0' && p.i==input.Length ? result.ToString("G29",CultureInfo.InvariantCulture) : null;
        }
        catch (Exception e) when (e is ArithmeticException or FormatException) { return null; }
    }
    char Peek
    {
        get
        {
            while(i<text.Length && char.IsWhiteSpace(text[i])) i++;
            return i<text.Length ? text[i] : '\0';
        }
    }
    decimal Expression()
    {
        var v=Product();
        while(Peek is '+' or '-') v=text[i++]=='+' ? v+Product() : v-Product();
        return v;
    }
    decimal Product()
    {
        var v=Atom();
        while(Peek is '*' or '/' or '%') v=text[i++] switch { '*' => v*Atom(), '/' => v/Atom(), _=>v%Atom() };
        return v;
    }
    decimal Atom()
    {
        if (Peek is '-' or '+') return text[i++]=='-' ? -Atom() : Atom();
        if (Peek=='(')
        {
            i++;
            var v=Expression();
            if (Peek!=')') throw new FormatException();
            i++;
            return v;
        }
        int start=i;
        while (i<text.Length && (char.IsAsciiDigit(text[i]) || text[i]=='.')) i++;
        return decimal.Parse(text[start..i],NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture);
    }
}

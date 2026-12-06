using System;
using System.Globalization;
using System.Text;

namespace NotchBar.Services;

internal static class ClockFormat
{
    // Arabic month and day names with the Gregorian calendar (ar-SA defaults to Hijri).
    static readonly CultureInfo Ar = CultureInfo.GetCultureInfo("ar-EG");

    public static string Time(DateTime t, AppSettings s) =>
        Digits(t.ToString(s.Use24Hour ? "H:mm" : "h:mm", CultureInfo.InvariantCulture), s);

    public static string Date(DateTime t, AppSettings s) =>
        Digits(Lang.En ? t.ToString("dddd, MMMM d", CultureInfo.GetCultureInfo("en-US")) : t.ToString("dddd، d MMMM", Ar), s);

    /// <summary>A number with a fraction, e.g. 0.3. With Arabic digits the separator is "٫":
    /// a plain dot looks just like the Arabic zero "٠".</summary>
    public static string Decimal(double v, AppSettings s)
    {
        string txt = Digits(v.ToString("0.#", CultureInfo.InvariantCulture), s);
        return s.ArabicDigits ? txt.Replace('.', '٫') : txt;
    }

    public static string Duration(TimeSpan d, AppSettings s)
    {
        string txt = d.TotalHours >= 1
            ? $"{(int)d.TotalHours}:{d.Minutes:00}:{d.Seconds:00}"
            : $"{d.Minutes}:{d.Seconds:00}";
        return Digits(txt, s);
    }

    /// <summary>Turn 0-9 into ٠-٩ (and the other way) to follow the user's choice.</summary>
    public static string Digits(string text, AppSettings s)
    {
        var sb = new StringBuilder(text.Length);
        foreach (char c in text)
        {
            if (s.ArabicDigits && c >= '0' && c <= '9') sb.Append((char)('٠' + (c - '0')));
            else if (!s.ArabicDigits && c >= '٠' && c <= '٩') sb.Append((char)('0' + (c - '٠')));
            else sb.Append(c);
        }
        return sb.ToString();
    }
}

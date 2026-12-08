using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;

namespace NotchBar.Services;

/// <summary>
/// Arabic / English. Texts written in code use <see cref="T"/>; texts written in XAML stay in Arabic
/// there and are swapped by <see cref="Translate"/>, which remembers the original so it can switch back.
/// </summary>
internal static class Lang
{
    public static bool En { get; private set; }
    public static FlowDirection Dir => En ? FlowDirection.LeftToRight : FlowDirection.RightToLeft;

    static readonly CultureInfo EnCulture = CultureInfo.GetCultureInfo("en-US");
    public static CultureInfo Culture => En ? EnCulture : CultureInfo.GetCultureInfo("ar-EG");

    /// <summary>Pick the language from the settings; "System" follows the Windows display language.</summary>
    public static bool Apply(AppSettings s)
    {
        bool en = s.Language switch
        {
            UiLanguage.English => true,
            UiLanguage.Arabic => false,
            _ => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName != "ar",
        };
        bool changed = en != En;
        En = en;
        return changed;
    }

    public static string T(string ar, string en) => En ? en : ar;

    // Arabic text in the XAML files → English.
    static readonly Dictionary<string, string> Map = new()
    {
        // settings window
        ["إعدادات النوتش"] = "NotchBar settings",
        ["اللغة · Language"] = "Language · اللغة",
        ["لغة النوتش وهذه النافذة"] = "For the notch and this window",
        ["المظهر"] = "Appearance",
        ["ملتصق"] = "Attached",
        ["صغير"] = "Mini",
        ["زجاجي"] = "Glass",
        ["الشكل"] = "Shape",
        ["اختر شكل النوتش"] = "Choose how the notch looks",
        ["حسب ويندوز"] = "System",
        ["داكن"] = "Dark",
        ["فاتح"] = "Light",
        ["الوضع"] = "Mode",
        ["داكن أو فاتح للنوتش وهذه النافذة"] = "Dark or light, for the notch and this window",
        ["أزرق"] = "Blue",
        ["أخضر"] = "Green",
        ["بنفسجي"] = "Purple",
        ["وردي"] = "Pink",
        ["ذهبي"] = "Gold",
        ["لون التمييز"] = "Accent color",
        ["لون مؤشّر الصوت"] = "Color of the sound indicator",
        ["افتراضي"] = "Default",
        ["إرجاع الشفافية إلى 100%"] = "Reset opacity to 100%",
        ["شفافية الخلفية"] = "Background opacity",
        ["الكتابة تبقى واضحة"] = "Text stays fully visible",
        ["الساعة"] = "Clock",
        ["شكل الأرقام"] = "Digits",
        ["12 ساعة"] = "12-hour",
        ["24 ساعة"] = "24-hour",
        ["نظام الوقت"] = "Time format",
        ["إظهار التاريخ"] = "Show date",
        ["عندما يكبر النوتش"] = "When the notch is expanded",
        ["الصوت"] = "Sound",
        ["الضغط على اسم المقطع"] = "Click the media title",
        ["ينقلك إلى التبويب أو التطبيق الذي يشغّله"] = "Takes you to the tab or app that plays it",
        ["إيقاف المقطع الآخر تلقائياً"] = "Pause the other source automatically",
        ["عندما يبدأ مقطع، يتوقف الذي كان يشتغل (للمقاطع فقط، ليس للألعاب)"] =
            "When something starts playing, the one that was playing pauses (media only, not games)",
        ["إظهار عدد المصادر التي تعمل"] = "Show the number of playing sources",
        ["رقم صغير على النوتش عندما يشتغل أكثر من مصدر"] = "A small number on the notch when more than one source plays",
        ["السلوك"] = "Behavior",
        ["سرعة التكبير"] = "Hover delay",
        ["كم يبقى الماوس على النوتش قبل أن يكبر"] = "How long the mouse rests on the notch before it expands",
        ["الضغط يصل لما خلف النوتش الصغير"] = "Click through the small notch",
        ["تستطيع الضغط على أزرار البرنامج تحته. يكبر النوتش عندما تُبقي الماوس عليه، وعجلة الماوس تعمل بعد أن يكبر."] =
            "You can click the buttons of the app underneath. The notch expands when the mouse rests on it, and the mouse wheel works once it has expanded.",
        ["يظهر بالماوس"] = "Show on mouse",
        ["مخفي دائماً"] = "Always hidden",
        ["ظاهر دائماً"] = "Always shown",
        ["في ملء الشاشة"] = "In fullscreen",
        ["أثناء اللعب أو مشاهدة فيديو بملء الشاشة"] = "While gaming or watching a fullscreen video",
        ["التشغيل مع ويندوز"] = "Start with Windows",
        ["يبدأ تلقائياً عند تشغيل الجهاز"] = "Starts automatically when you sign in",
        ["التغييرات تُحفظ وتظهر مباشرة على النوتش أعلى الشاشة."] = "Changes are saved and show on the notch right away.",
        ["لمحة عند تغيّر المقطع"] = "Show new tracks",
        ["حول"] = "About",
        ["لا يتصل بالإنترنت ولا يجمع أي بيانات. كل شيء يبقى على جهازك."] =
            "Never goes online and collects no data. Everything stays on your computer.",
        ["صفحة المشروع"] = "Project page",
        ["الإبلاغ عن مشكلة"] = "Report a problem",
        ["سجل الأخطاء"] = "Error log",
        ["أرفقه مع البلاغ إن وُجد"] = "Attach it to your report if there is one",
        ["يكبر النوتش لحظة ليعرض المقطع الجديد"] = "The notch opens for a moment to show what started playing",
        ["المؤقت"] = "Timer",
        ["مدة البومودورو"] = "Pomodoro length",
        ["تركيز ثم استراحة، 4 جولات ثم استراحة طويلة. اضغط على الساعة في النوتش لتبدأ."] =
            "Focus, then a break; 4 rounds, then a long break. Click the clock on the notch to start.",
        ["صوت التنبيه"] = "Alert sound",
        ["صوت إشعارات ويندوز عند انتهاء الوقت"] = "Windows' notification sound when time is up",
        ["المؤشرات"] = "Indicators",
        ["البطارية"] = "Battery",
        ["نسبة البطارية، وأيقونة على النوتش الصغير عند الشحن أو انخفاضها"] =
            "Battery level, and an icon on the small notch while charging or when low",
        ["المايكروفون"] = "Microphone",
        ["نقطة حمراء عندما يستخدم برنامج المايكروفون، مع زر للكتم"] = "A red dot while an app uses the microphone, with a mute button",

        ["من المتصفح"] = "From the browser",
        ["إضافة المتصفح"] = "Browser extension",
        ["طريقة التثبيت"] = "How to install",
        ["فتح مجلد الإضافة"] = "Open extension folder",
        ["تم ✓"] = "Done ✓",
        ["إعادة الاتصال"] = "Reconnect",
        ["تجربة على النوتش"] = "Test on the notch",
        ["تنزيل وهمي على النوتش، بدون المتصفح: لو ظهر، فالنوتش سليم"] = "A pretend download on the notch, without the browser: if it shows, the notch is fine",
        ["تقدّم التنزيل"] = "Download progress",
        ["حلقة ونسبة أثناء التنزيل، و«تم التنزيل» عند الانتهاء"] = "A ring and a percentage while downloading, and “Downloaded” when done",
        ["انتهى الرد"] = "Reply finished",
        ["تنبيه عندما ينتهي رد الذكاء الاصطناعي وأنت في نافذة أخرى"] = "A heads-up when an AI reply finishes while you're in another window",
        ["نجح البناء أو فشل، من صفحات Actions والطلبات المفتوحة"] = "Build passed or failed, from open Actions and pull request pages",
        ["الاجتماع القادم"] = "Next meeting",
        ["عدّ تنازلي قبل 10 دقائق، ويكبر النوتش قبل دقيقة. يحتاج تبويب التقويم مفتوحاً وتنبيهاته مفعّلة"] =
            "A countdown from 10 minutes before; the notch opens a minute before. Needs the calendar tab open with its notifications on",
        ["رسائل جديدة"] = "New messages",
        ["لمحة عند كل رسالة"] = "Peek at each message",
        ["تطلع 3 ثوانٍ لما توصل رسالة وأنت برا التبويب"] = "Shows for 3 seconds when a message arrives while you're in another tab",
        ["اسم المرسل أو القروب"] = "Sender or group name",
        ["يحتاج إشعارات الموقع مسموحة في المتصفح. بدونها يطلع اسم التطبيق بس"] = "Needs the site's notifications allowed in the browser. Without them, only the app's name shows",
        ["نص الرسالة"] = "Message text",
        ["أول كلمات الرسالة بعد الاسم. انتبه: أي أحد يشوف شاشتك يقرأها"] = "The first words of the message after the name. Anyone who can see your screen can read them",
        ["نقطة صغيرة بجانب الساعة، والتفاصيل عندما يكبر النوتش. يحتاج التبويب مفتوحاً"] =
            "A small dot next to the clock, details when the notch opens. Needs the tab open",
        ["كل شيء يبقى في جهازك: المتصفح يرسل للنوتش مباشرة بدون إنترنت، ولا يُحفظ شيء. الإضافة تقرأ فقط المواقع المفعّلة هنا."] =
            "Everything stays on your PC: the browser talks to the notch directly, without the internet, and nothing is saved. The extension only reads the sites switched on here.",

        ["الإضافات"] = "Mods",
        ["شكل النوتش"] = "Notch shape",
        ["إضافة تغيّر حجم النوتش وزواياه وألوانه"] = "A mod that changes the notch's size, corners and colors",
        ["الخلفية"] = "Background",
        ["رسمة خلف محتوى النوتش، بعضها يتحرك مع الصوت"] = "A drawing behind the notch's content; some move with the sound",
        ["الإضافة مجلد فيه ملف mod.json. الإضافات رسومات فقط: لا تشغّل برامج ولا تصل إلى ملفاتك أو الإنترنت."] =
            "A mod is a folder with a mod.json file. Mods are drawings only: they can't run programs or reach your files or the internet.",
        ["فتح مجلد الإضافات"] = "Open mods folder",
        ["إعادة التحميل"] = "Reload",
        ["طريقة صنع إضافة"] = "How to make a mod",

        // notch
        ["السابق"] = "Previous",
        ["تشغيل / إيقاف"] = "Play / Pause",
        ["التالي"] = "Next",
        ["صوت كل برنامج"] = "Volume per app",
        ["الأصوات"] = "Sounds",
        ["رجوع"] = "Back",
        ["لا يوجد برنامج يشغّل صوتاً الآن"] = "No app is playing sound right now",
    };

    // element → (property name → original Arabic text)
    static readonly ConditionalWeakTable<DependencyObject, Dictionary<string, string>> Originals = new();

    /// <summary>Put every XAML text under <paramref name="root"/> in the current language.</summary>
    public static void Translate(DependencyObject root)
    {
        Visit(root);
        foreach (object child in LogicalTreeHelper.GetChildren(root))
            if (child is DependencyObject d) Translate(d);
    }

    static void Visit(DependencyObject d)
    {
        switch (d)
        {
            case Window w:
                w.Title = Swap(d, "Title", w.Title);
                break;
            case TextBlock tb:
                tb.Text = Swap(d, "Text", tb.Text);
                break;
            case ContentControl cc when cc.Content is string s:
                cc.Content = Swap(d, "Content", s);
                break;
        }
        if (d is FrameworkElement fe && fe.ToolTip is string tip)
            fe.ToolTip = Swap(d, "ToolTip", tip);
    }

    static string Swap(DependencyObject d, string prop, string current)
    {
        var saved = Originals.GetOrCreateValue(d);
        if (!saved.TryGetValue(prop, out string? arabic))
        {
            if (!Map.ContainsKey(current)) return current; // not a fixed UI text
            saved[prop] = arabic = current;
        }
        return En ? Map[arabic] : arabic;
    }
}

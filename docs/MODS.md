# صنع إضافة لـ NotchBar · Making a NotchBar mod

الإضافة **مجلد** داخل مجلد الإضافات، فيه ملف اسمه `mod.json`، وقد يكون معه ملف رسم `.xaml` وصور.

مجلد الإضافات: `%AppData%\NotchBar\mods`
(أو من الإعدادات ← الإضافات ← «فتح مجلد الإضافات»)

عند أول تشغيل ينسخ NotchBar أربع إضافات أمثلة إلى هذا المجلد. انسخ أي واحدة منها وعدّل عليها، فهي أسهل بداية.

**كل حفظ يظهر مباشرة على النوتش**: لا تحتاج إعادة تشغيل. وإذا كان في الملف خطأ، يظهر سببه باللون الأحمر في الإعدادات ← الإضافات.

---

## نوعا الإضافات

| النوع | يغيّر | يُكتب في |
|---|---|---|
| **شكل** (`skin`) | حجم النوتش، زواياه، بعده عن الحافة، ألوانه | `mod.json` فقط |
| **خلفية** (`background`) | رسمة خلف محتوى النوتش: ثابتة، متحركة، أو تتحرك مع الصوت | `mod.json` + ملف `.xaml` |

الإضافة الواحدة تقدر تحتوي النوعين. في الإعدادات تختار **شكلاً واحداً** و**خلفية واحدة**، ويعملان معاً.

---

## mod.json

```json
{
  "name": "My mod",
  "nameAr": "إضافتي",
  "author": "اسمك",
  "version": "1.0",
  "description": "What it does",
  "descriptionAr": "ماذا تفعل",

  "skin": { ... },
  "background": { ... }
}
```

- `name` و`description` تظهر في الواجهة الإنجليزية، و`nameAr` و`descriptionAr` في العربية (إن وُجدت).
- يجب أن يوجد `skin` أو `background` أو كلاهما.
- يُسمح بالتعليقات `//` داخل الملف.

---

## الشكل (skin)

كل القيم اختيارية؛ أي قيمة لا تكتبها تبقى كما هي في الشكل الأساسي.

```json
"skin": {
  "base": "glass",
  "width": 96,
  "mediaWidth": 220,
  "height": 28,
  "openWidth": 380,
  "openHeight": 170,
  "clockWidth": 220,
  "clockHeight": 96,
  "radius": 14,
  "openRadius": 26,
  "top": 6,
  "border": 1,
  "ears": false,
  "allCorners": true,
  "colors": {
    "dark":  { "background": ["#F2202634", "#F20B0D12"], "border": "#30FFFFFF", "accent": "#F472B6" },
    "light": { "background": "#F7FFFFFF", "border": "#1F000000" }
  }
}
```

| المفتاح | المعنى | الحدود |
|---|---|---|
| `base` | الشكل الذي تبدأ منه: `attached` ملتصق، `mini` صغير، `glass` زجاجي. بدونه يُستخدم الشكل المختار في الإعدادات | |
| `width` | عرض النوتش الصغير (الساعة فقط) | 40 – 240 |
| `mediaWidth` | عرض النوتش الصغير أثناء تشغيل مقطع | 60 – 300 |
| `height` | ارتفاع النوتش الصغير | 14 – 48 |
| `openWidth` / `openHeight` | حجم النوتش الكبير مع مقطع | 300 – 420 / 140 – 230 |
| `clockWidth` / `clockHeight` | حجم النوتش الكبير بدون مقطع | 160 – 320 / 80 – 160 |
| `radius` / `openRadius` | استدارة الزوايا صغيراً / كبيراً | 0 – 40 |
| `top` | المسافة من أعلى الشاشة (0 = ملتصق بالحافة) | 0 – 20 |
| `border` | سُمك الإطار | 0 – 3 |
| `ears` | المنحنيات الصغيرة التي تدمج النوتش بحافة الشاشة (فقط عندما `top` = 0) | |
| `allCorners` | استدارة الزوايا الأربع (وإلا السفليتان فقط) | |

الحدود تحمي النوتش: أي رقم خارجها يُقرّب لأقرب حد.

**الألوان** لكل وضع (`dark` داكن، `light` فاتح):
- `background`: لون واحد `"#RRGGBB"` أو `"#AARRGGBB"` (AA = الشفافية)، أو قائمة من 2 إلى 4 ألوان لتدرّج من الأعلى للأسفل.
- `border`: لون الإطار.
- `accent`: لون التمييز (مؤشر الصوت، الأزرار، وأيضاً خلفيات الإضافات التي تستخدم `Accent`).

شريط «شفافية الخلفية» في الإعدادات يعمل على ألوان الإضافة أيضاً.

---

## الخلفية (background)

```json
"background": {
  "file": "background.xaml",
  "audio": true,
  "show": "always",
  "opacity": 0.8
}
```

| المفتاح | المعنى |
|---|---|
| `file` | ملف الرسم داخل مجلد الإضافة (افتراضياً `background.xaml`) |
| `audio` | `true` إذا كانت الرسمة تستخدم مستوى الصوت. بدونها لا يُقرأ الصوت أبداً |
| `show` | `always` دائماً، `small` النوتش الصغير فقط، `big` النوتش الكبير فقط |
| `opacity` | شفافية الطبقة كاملة، من 0.05 إلى 1 |

الطبقة تُرسم **خلف** النصوص والأزرار، داخل زوايا النوتش، ولا تستقبل الماوس.

### ملف XAML

XAML هي لغة رسم واجهات ويندوز (WPF). أبسط مثال: دائرة بلون التمييز يكبر حجمها مع الصوت:

```xml
<Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
    <Ellipse Width="120" Height="120" Fill="{Binding Accent}" RenderTransformOrigin="0.5,0.5">
        <Ellipse.RenderTransform>
            <ScaleTransform ScaleX="{Binding Level}" ScaleY="{Binding Level}"/>
        </Ellipse.RenderTransform>
    </Ellipse>
</Grid>
```

### البيانات التي تقدر ترسم بها

اكتبها هكذا: `{Binding اسم}`

| الاسم | القيمة |
|---|---|
| `Level` | مستوى الصوت الحالي، من 0 إلى 1 (يرتفع بسرعة وينزل بنعومة) |
| `Left` / `Right` | مستوى القناة اليسرى / اليمنى |
| `Pulse` | يصير 1 عند كل ضربة إيقاع ثم يخفت |
| `[0]` … `[15]` | آخر 16 مستوى (حوالي نصف ثانية)، `[0]` الأحدث. مثال: `{Binding [3]}` |
| `IsOpen` | `True` عندما يكون النوتش كبيراً |
| `IsPlaying` | `True` أثناء التشغيل |
| `Title` / `Artist` | اسم المقطع والقناة أو الفنان |
| `Thumbnail` | صورة المقطع: `<Image Source="{Binding Thumbnail}"/>` |
| `Progress` | موضع المقطع، من 0 إلى 1 |
| `Accent` / `AccentColor` | لون التمييز (فرشاة / لون) |

**تحويل المدى** بـ `NB.Map`: يحوّل 0 – 1 إلى أي مدى تريده:

```xml
Height="{Binding Level, Converter={StaticResource NB.Map}, ConverterParameter='4,24'}"
```
(صوت 0 ← ارتفاع 4، صوت 1 ← ارتفاع 24)

### الحركة بدون صوت

حركة تبدأ مع `Loaded` وتتكرر للأبد. تتوقف تلقائياً كلما اختفت الطبقة (النوتش في وضع آخر، ملء الشاشة…):

```xml
<Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
      xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
    <Rectangle Fill="{Binding Accent}" Width="40">
        <Rectangle.RenderTransform><TranslateTransform x:Name="Move"/></Rectangle.RenderTransform>
    </Rectangle>
    <Grid.Triggers>
        <EventTrigger RoutedEvent="Loaded">
            <BeginStoryboard>
                <Storyboard RepeatBehavior="Forever" AutoReverse="True">
                    <DoubleAnimation Storyboard.TargetName="Move" Storyboard.TargetProperty="X"
                                     From="-150" To="150" Duration="0:0:4"/>
                </Storyboard>
            </BeginStoryboard>
        </EventTrigger>
    </Grid.Triggers>
</Grid>
```

### الصور

ضع الصورة في مجلد الإضافة واكتب اسمها فقط: `<Image Source="glow.png"/>` أو `<ImageBrush ImageSource="glow.png"/>`.
الأنواع: png, jpg, gif, bmp. لا مجلدات فرعية ولا روابط.

---

## الأمان: ماذا يُسمح وماذا يُمنع

الإضافات **رسومات فقط**. قبل تحميل أي ملف XAML يفحصه NotchBar، ويرفضه إذا وجد أي شيء خارج القائمة المسموحة، ثم يحمّله بقارئ ويندوز المقيَّد.

**المسموح:**
- التخطيط: `Grid`, `Canvas`, `StackPanel`, `DockPanel`, `WrapPanel`, `Border`, `Viewbox`
- الأشكال: `Rectangle`, `Ellipse`, `Path`, `Line`, `Polyline`, `Polygon`
- النص والصور: `TextBlock`, `Run`, `LineBreak`, `Image`
- الألوان: `SolidColorBrush`, `LinearGradientBrush`, `RadialGradientBrush`, `ImageBrush`
- الأشكال الهندسية، التحويلات (`Scale/Rotate/Translate/SkewTransform`)، `BlurEffect`, `DropShadowEffect`
- الحركة: `Storyboard`، الحركات وإطاراتها، دوال التنعيم (`SineEase`…)
- `{Binding}` للقراءة فقط، و`{StaticResource}`, `{DynamicResource}`

**الممنوع:**
- أي كود أو برنامج، أو أي namespace غير WPF الأساسي (لا `clr-namespace`)
- الأزرار ومربعات الكتابة وأي عنصر يتفاعل
- الروابط (`http://`, `file:`, `pack:`) والمسارات (`..`, `C:\`)
- `x:Class`, `x:Static`, `x:Type`, `ResourceDictionary`, وملفات XAML أخرى
- ربط يصل إلى النوتش نفسه أو يكتب فيه (`AncestorType`, `TwoWay`…)
- ملف أكبر من 200 كيلوبايت أو فيه أكثر من 2000 عنصر

الإضافة لا تستطيع تشغيل برامج، ولا قراءة ملفاتك، ولا الاتصال بالإنترنت. مستوى الصوت يُقرأ من مؤشر ويندوز (نفس الشريط المتحرك في قائمة الصوت)، وليس من الصوت نفسه.

---

## الأداء

- الطبقة ترسم على المعالج (مثل باقي النوتش). الحركة محدودة بـ 30 إطاراً في الثانية.
- مستوى الصوت يُقرأ فقط والطبقة ظاهرة و`audio: true`. في الصمت يتوقف الرسم ويبطؤ الفحص.
- الحركات تتوقف تماماً عندما تكون الطبقة مخفية.
- `BlurEffect` و`DropShadowEffect` ثقيلة على المعالج؛ استخدم التدرّجات (`RadialGradientBrush`) بدلها قدر الإمكان.
- خلفية متحركة دائماً (`show: always`) تستهلك أكثر من خلفية للنوتش الكبير فقط (`show: big`).

---

## English summary

A mod is a folder in `%AppData%\NotchBar\mods` with a `mod.json`. It can have a **skin** (sizes, corners, distance from the top, colors; JSON only) and/or a **background** (a XAML drawing behind the notch's content, optionally driven by the sound level). Changes show live; errors show in Settings → Mods.

Backgrounds bind to `Level`, `Left`, `Right`, `Pulse`, `[0]`–`[15]`, `IsOpen`, `IsPlaying`, `Title`, `Artist`, `Thumbnail`, `Progress`, `Accent`, `AccentColor`; `NB.Map` with `ConverterParameter='min,max'` maps 0–1 to any range. Storyboards started on `Loaded` pause while the layer is hidden, at 30 fps.

XAML is checked against an allow-list (panels, shapes, text, images from the mod folder, brushes, geometry, transforms, two effects, animations) and then loaded with WPF's restrictive reader: no code, no `clr-namespace`, no controls, no URLs or paths, no `x:Static`/`x:Type`/`x:Class`, no other XAML files, read-only bindings that can't reach outside the mod. The tables above list every limit.

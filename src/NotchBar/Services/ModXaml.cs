using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Media.Animation;
using System.Xml;
using System.Xml.Linq;

namespace NotchBar.Services;

/// <summary>
/// Loads a mod's XAML safely. XAML can normally create any .NET object (and through some of them
/// run programs or read files), so before WPF sees the file it is checked against an allow-list:
/// shapes, panels, text, brushes, transforms, effects and animations only; no code, no web or
/// file addresses, no other XAML files. Then it is parsed with WPF's restrictive reader as well.
/// </summary>
internal static class ModXaml
{
    const string Wpf = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    const string X = "http://schemas.microsoft.com/winfx/2006/xaml";
    const int MaxBytes = 200 * 1024;
    const int MaxElements = 2000;

    static readonly HashSet<string> Elements = new(StringComparer.Ordinal)
    {
        // layout and shapes
        "Grid", "Canvas", "StackPanel", "DockPanel", "WrapPanel", "Border", "Viewbox",
        "RowDefinition", "ColumnDefinition",
        "Rectangle", "Ellipse", "Path", "Line", "Polyline", "Polygon",
        "TextBlock", "Run", "LineBreak", "Image",
        // brushes
        "SolidColorBrush", "LinearGradientBrush", "RadialGradientBrush", "GradientStop", "GradientStopCollection", "ImageBrush",
        // geometry
        "EllipseGeometry", "RectangleGeometry", "LineGeometry", "PathGeometry", "PathFigure", "PathFigureCollection",
        "PathSegmentCollection", "LineSegment", "ArcSegment", "BezierSegment", "QuadraticBezierSegment",
        "PolyLineSegment", "PolyBezierSegment", "GeometryGroup", "CombinedGeometry",
        // transforms and effects
        "ScaleTransform", "RotateTransform", "TranslateTransform", "SkewTransform", "TransformGroup",
        "BlurEffect", "DropShadowEffect",
        // animation
        "EventTrigger", "BeginStoryboard", "Storyboard",
        "DoubleAnimation", "ColorAnimation", "PointAnimation", "ThicknessAnimation",
        "DoubleAnimationUsingKeyFrames", "ColorAnimationUsingKeyFrames",
        "LinearDoubleKeyFrame", "EasingDoubleKeyFrame", "SplineDoubleKeyFrame", "DiscreteDoubleKeyFrame",
        "LinearColorKeyFrame", "EasingColorKeyFrame", "SplineColorKeyFrame", "DiscreteColorKeyFrame",
        "SineEase", "QuadraticEase", "CubicEase", "QuarticEase", "QuinticEase", "PowerEase",
        "ExponentialEase", "CircleEase", "BackEase", "ElasticEase", "BounceEase",
    };

    // Owners of attached properties that may be used, e.g. Grid.Row, Canvas.Left, Storyboard.TargetName.
    static readonly HashSet<string> AttachedOwners = new(StringComparer.Ordinal)
    {
        "Grid", "Canvas", "DockPanel", "Panel", "Storyboard", "RenderOptions", "Timeline", "TextOptions",
    };

    // Markup extensions allowed in attribute values.
    static readonly HashSet<string> Extensions = new(StringComparer.Ordinal)
    {
        "Binding", "StaticResource", "DynamicResource", "RelativeSource", "x:Null",
    };

    static readonly Regex LocalImage = new(@"^[A-Za-z0-9_\-]+\.(png|jpg|jpeg|gif|bmp)$", RegexOptions.IgnoreCase);

    public static bool IsPlainFileName(string name, string ext) =>
        Regex.IsMatch(name, @"^[A-Za-z0-9_\-]+" + Regex.Escape(ext) + "$", RegexOptions.IgnoreCase);

    /// <summary>Load and check a mod's background. Returns null and an error message when it is not allowed.</summary>
    public static ModVisual? Load(ModInfo mod, out string? error)
    {
        error = null;
        try
        {
            string path = Path.Combine(mod.Dir, mod.Background!.File!);
            var fi = new FileInfo(path);
            if (!fi.Exists) { error = $"{mod.Background.File} not found"; return null; }
            if (fi.Length > MaxBytes) { error = $"{mod.Background.File} is bigger than 200 KB"; return null; }
            string text = File.ReadAllText(path, Encoding.UTF8);

            error = Check(text);
            if (error != null) return null;

            var pc = new ParserContext { BaseUri = new Uri(mod.Dir.TrimEnd('\\', '/') + Path.DirectorySeparatorChar) };
            pc.XmlnsDictionary.Add("", Wpf);
            pc.XmlnsDictionary.Add("x", X);
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(text));
            object root = XamlReader.Load(stream, pc, useRestrictiveXamlReader: true);
            if (root is not FrameworkElement fe) { error = "the file must start with a panel or a shape (Grid, Canvas, Border…)"; return null; }
            var boards = new List<(FrameworkElement, Storyboard)>();
            TakeStoryboards(fe, boards);
            return new ModVisual(fe, boards);
        }
        catch (Exception ex)
        {
            error = ex is XamlParseException xp ? $"line {xp.LineNumber}: {xp.Message}" : ex.Message;
            return null;
        }
    }

    /// <summary>The allow-list check. Returns the first problem found, or null.</summary>
    public static string? Check(string text)
    {
        XDocument doc;
        try
        {
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
            using var xr = XmlReader.Create(new StringReader(text), settings);
            doc = XDocument.Load(xr, LoadOptions.SetLineInfo);
        }
        catch (Exception ex) { return "not valid XML: " + ex.Message; }

        if (doc.Root == null) return "empty file";
        if (doc.Nodes().Any(n => n is XProcessingInstruction)) return "processing instructions are not allowed";

        int count = 0;
        foreach (var el in doc.Root.DescendantsAndSelf())
        {
            if (++count > MaxElements) return $"too many elements (more than {MaxElements})";
            string where = el is IXmlLineInfo li && li.HasLineInfo() ? $"line {li.LineNumber}: " : "";

            if (el.Name.NamespaceName != Wpf) return where + $"element <{el.Name.LocalName}> is not allowed (only WPF shapes, panels, brushes and animations)";
            string local = el.Name.LocalName;
            int dot = local.IndexOf('.');
            if (dot >= 0)
            {
                // property element, e.g. <Rectangle.RenderTransform> or <Grid.Triggers>
                string owner = local[..dot], prop = local[(dot + 1)..];
                if (!Elements.Contains(owner) || !IsIdentifier(prop) || prop is "MergedDictionaries")
                    return where + $"<{local}> is not allowed";
            }
            else if (!Elements.Contains(local))
            {
                return where + $"element <{local}> is not allowed";
            }

            foreach (var a in el.Attributes())
            {
                string? problem = CheckAttribute(el, a);
                if (problem != null) return where + problem;
            }

            foreach (var t in el.Nodes().OfType<XText>())
                if (HasAddress(t.Value)) return where + "web or file addresses are not allowed";
        }
        return null;
    }

    static string? CheckAttribute(XElement el, XAttribute a)
    {
        if (a.IsNamespaceDeclaration)
            return a.Value is Wpf or X ? null : $"namespace \"{a.Value}\" is not allowed";

        string name = a.Name.LocalName;
        if (a.Name.NamespaceName == X)
            return name is "Name" or "Key" ? null : $"x:{name} is not allowed";
        if (a.Name.NamespaceName.Length > 0) return $"attribute {a.Name} is not allowed";

        int dot = name.IndexOf('.');
        if (dot >= 0 && !AttachedOwners.Contains(name[..dot])) return $"attribute {name} is not allowed";

        string v = a.Value;
        // Pictures: only files sitting next to the XAML file.
        if (name is "Source" or "ImageSource")
        {
            bool ok = (name == "Source" && el.Name.LocalName == "Image") || (name == "ImageSource" && el.Name.LocalName == "ImageBrush");
            if (!ok) return $"{name} is not allowed here";
            if (Regex.IsMatch(v, @"^\{Binding\s+(Path=)?Thumbnail\s*\}$")) return null; // the track's artwork
            return LocalImage.IsMatch(v) ? null : $"{name} must be a picture file in the mod folder (e.g. glow.png)";
        }
        if (HasAddress(v)) return $"{name}: web or file addresses are not allowed";

        string t = v.TrimStart();
        if (t.StartsWith("{", StringComparison.Ordinal) && !t.StartsWith("{}", StringComparison.Ordinal))
        {
            // every {Extension …} in the value, nested ones included
            foreach (Match m in Regex.Matches(t, @"\{\s*([A-Za-z_:][\w:.]*)"))
            {
                string ext = m.Groups[1].Value;
                if (!Extensions.Contains(ext)) return $"{{{ext}}} is not allowed in {name}";
            }
            // Bindings read the mod's own data; they may not reach up into the notch or write back to it.
            if (Regex.IsMatch(t, @"AncestorType|FindAncestor|PreviousData|TwoWay|OneWayToSource|UpdateSourceTrigger", RegexOptions.IgnoreCase))
                return $"{name}: bindings may only read the mod data";
        }
        return null;
    }

    static bool HasAddress(string v) =>
        v.Contains("://", StringComparison.Ordinal) || v.Contains("..", StringComparison.Ordinal) ||
        v.Contains(":\\", StringComparison.Ordinal) || v.StartsWith("\\\\", StringComparison.Ordinal) ||
        v.Contains("pack:", StringComparison.OrdinalIgnoreCase) || v.Contains("file:", StringComparison.OrdinalIgnoreCase);

    static bool IsIdentifier(string s) => s.Length > 0 && s.All(c => char.IsLetterOrDigit(c) || c == '_');

    /// <summary>
    /// Storyboards started on "Loaded" are taken out of the XAML and run by <see cref="ModVisual"/>,
    /// so they can be paused while the layer is hidden. They run at 30 frames a second unless the
    /// mod asks otherwise: plenty for a background, half the work.
    /// </summary>
    static void TakeStoryboards(DependencyObject d, List<(FrameworkElement, Storyboard)> boards)
    {
        if (d is FrameworkElement fe)
        {
            foreach (var trigger in fe.Triggers.ToList())
            {
                if (trigger is not EventTrigger et || et.RoutedEvent != FrameworkElement.LoadedEvent) continue;
                if (et.Actions.Count == 0 || !et.Actions.All(a => a is BeginStoryboard { Storyboard: not null })) continue;
                foreach (BeginStoryboard bs in et.Actions)
                {
                    var sb = bs.Storyboard.IsFrozen ? bs.Storyboard.Clone() : bs.Storyboard;
                    if (Timeline.GetDesiredFrameRate(sb) == null) Timeline.SetDesiredFrameRate(sb, 30);
                    boards.Add((fe, sb));
                }
                try { fe.Triggers.Remove(trigger); }
                catch { boards.RemoveAll(b => ReferenceEquals(b.Item1, fe)); } // leave it as written
            }
        }
        foreach (object child in LogicalTreeHelper.GetChildren(d))
            if (child is DependencyObject c) TakeStoryboards(c, boards);
    }
}

/// <summary>A loaded mod background and its animations.</summary>
public sealed class ModVisual
{
    public FrameworkElement Root { get; }
    readonly List<(FrameworkElement Owner, Storyboard Board)> _boards;
    bool _started, _running;

    public ModVisual(FrameworkElement root, List<(FrameworkElement, Storyboard)> boards)
    {
        Root = root;
        _boards = boards;
    }

    public void Play()
    {
        if (_running) return;
        _running = true;
        foreach (var (owner, board) in _boards)
        {
            try
            {
                if (_started) board.Resume(owner);
                else board.Begin(owner, true);
            }
            catch (Exception ex) { Log.Error("mod animation", ex); }
        }
        _started = true;
    }

    /// <summary>Hidden: the animations stop ticking until <see cref="Play"/>.</summary>
    public void Pause()
    {
        if (!_running) return;
        _running = false;
        foreach (var (owner, board) in _boards)
            try { board.Pause(owner); } catch { }
    }

    public void Stop()
    {
        foreach (var (owner, board) in _boards)
            try { board.Stop(owner); board.Remove(owner); } catch { }
        _running = _started = false;
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using ShotDesk.Core;

namespace ShotDesk.UI;

/// <summary>
/// Работа с содержимым заметки (FlowDocument): загрузка и сохранение, заголовки, зачёркивание, чек-листы, картинки.
/// Пункт чек-листа — абзац, который начинается с отдельного фрагмента «☐ » или «☑ »: так он без потерь
/// сохраняется и копируется как обычный текст.
/// </summary>
public static class NotesEditor
{
    public const string Unchecked = "☐";
    public const string Checked = "☑";
    const string BoxGap = " ";
    public const double H1Size = 22;
    public const double H2Size = 17.5;
    public const double BodySize = 14.5;
    const int MaxImageSide = 1600;

    // ───────────── документ ─────────────

    /// <summary>Пустой документ с типографикой заметок (отступы абзацев, межстрочный интервал).</summary>
    public static FlowDocument NewDocument()
    {
        var doc = new FlowDocument
        {
            FontFamily = new FontFamily("Segoe UI"),
            FontSize = BodySize,
            LineHeight = 23,
            PagePadding = new Thickness(2, 4, 2, 40),
            TextAlignment = TextAlignment.Left,
        };
        var para = new Style(typeof(Paragraph));
        para.Setters.Add(new Setter(Block.MarginProperty, new Thickness(0, 0, 0, 9)));
        doc.Resources.Add(typeof(Paragraph), para);
        var list = new Style(typeof(List));
        list.Setters.Add(new Setter(Block.MarginProperty, new Thickness(0, 0, 0, 9)));
        list.Setters.Add(new Setter(Block.PaddingProperty, new Thickness(22, 0, 0, 0)));
        doc.Resources.Add(typeof(List), list);
        var item = new Style(typeof(ListItem));
        item.Setters.Add(new Setter(Block.MarginProperty, new Thickness(0, 0, 0, 3)));
        doc.Resources.Add(typeof(ListItem), item);
        doc.Blocks.Add(new Paragraph());
        return doc;
    }

    /// <summary>Загружает содержимое в документ. Ошибка чтения — исключение (заметку тогда нельзя перезаписывать).</summary>
    public static void Load(FlowDocument doc, byte[]? content)
    {
        doc.Blocks.Clear();
        if (content == null || content.Length == 0) { doc.Blocks.Add(new Paragraph()); return; }
        using var ms = new MemoryStream(content);
        new TextRange(doc.ContentStart, doc.ContentEnd).Load(ms, DataFormats.XamlPackage);
        if (doc.Blocks.Count == 0) doc.Blocks.Add(new Paragraph());
        Sanitize(doc);
    }

    public static byte[] Save(FlowDocument doc)
    {
        using var ms = new MemoryStream();
        new TextRange(doc.ContentStart, doc.ContentEnd).Save(ms, DataFormats.XamlPackage);
        return ms.ToArray();
    }

    public static string PlainText(FlowDocument doc) =>
        new TextRange(doc.ContentStart, doc.ContentEnd).Text.Replace("\r\n", "\n").TrimEnd();

    /// <summary>Нет ни текста, ни картинок.</summary>
    public static bool IsEmpty(FlowDocument doc)
    {
        var text = PlainText(doc).Replace(Unchecked, "").Replace(Checked, "").Replace(BoxGap, "");
        return string.IsNullOrWhiteSpace(text) && !AllImages(doc).Any();
    }

    /// <summary>
    /// Убирает «зашитые» цвета, фон и шрифты (их записывает сохранение, их приносит вставка из браузера):
    /// иначе после смены темы текст остался бы тёмным на тёмном. Заголовки и чек-листы оформляются заново.
    /// </summary>
    public static void Sanitize(FlowDocument doc)
    {
        foreach (var el in AllElements(doc.Blocks))
        {
            el.ClearValue(TextElement.ForegroundProperty);
            el.ClearValue(TextElement.BackgroundProperty);
            el.ClearValue(TextElement.FontFamilyProperty);
            if (el is Paragraph p)
            {
                var size = p.ReadLocalValue(TextElement.FontSizeProperty);
                p.ClearValue(Block.MarginProperty);
                if (size is double d && d == H1Size) p.Margin = new Thickness(0, 10, 0, 8);
                else if (size is double d2 && d2 == H2Size) p.Margin = new Thickness(0, 6, 0, 6);
                else p.ClearValue(TextElement.FontSizeProperty);
                p.ClearValue(Block.LineHeightProperty);
                p.ClearValue(Block.TextAlignmentProperty);
            }
            else el.ClearValue(TextElement.FontSizeProperty);
            if (el is Block b && el is not List) { b.ClearValue(Block.PaddingProperty); }
        }
        foreach (var img in AllImages(doc)) StyleImage(img);
        RestyleChecklist(doc, animate: false);
    }

    static IEnumerable<TextElement> AllElements(BlockCollection blocks)
    {
        foreach (var b in blocks.ToList())
        {
            yield return b;
            switch (b)
            {
                case Paragraph p: foreach (var i in AllInlines(p.Inlines)) yield return i; break;
                case List l:
                    foreach (var li in l.ListItems.ToList())
                    {
                        yield return li;
                        foreach (var x in AllElements(li.Blocks)) yield return x;
                    }
                    break;
                case Section s: foreach (var x in AllElements(s.Blocks)) yield return x; break;
            }
        }
    }

    static IEnumerable<Inline> AllInlines(InlineCollection inlines)
    {
        foreach (var i in inlines.ToList())
        {
            yield return i;
            if (i is Span s) foreach (var x in AllInlines(s.Inlines)) yield return x;
        }
    }

    static IEnumerable<Paragraph> AllParagraphs(BlockCollection blocks) => AllElements(blocks).OfType<Paragraph>();

    static IEnumerable<Image> AllImages(FlowDocument doc)
    {
        foreach (var el in AllElements(doc.Blocks))
        {
            if (el is BlockUIContainer { Child: Image bi }) yield return bi;
            if (el is InlineUIContainer { Child: Image ii }) yield return ii;
        }
    }

    // ───────────── оформление выделения ─────────────

    public static bool IsBold(RichTextBox r) => r.Selection.GetPropertyValue(TextElement.FontWeightProperty) is FontWeight w && w >= FontWeights.SemiBold && !IsHeading(r);
    public static bool IsItalic(RichTextBox r) => r.Selection.GetPropertyValue(TextElement.FontStyleProperty) is FontStyle s && s == FontStyles.Italic;
    public static bool IsUnderline(RichTextBox r) => HasDecoration(r, TextDecorationLocation.Underline);
    public static bool IsStrike(RichTextBox r) => HasDecoration(r, TextDecorationLocation.Strikethrough);

    static bool HasDecoration(RichTextBox r, TextDecorationLocation loc) =>
        r.Selection.GetPropertyValue(Inline.TextDecorationsProperty) is TextDecorationCollection c && c.Any(d => d.Location == loc);

    public static void ToggleStrike(RichTextBox r)
    {
        bool has = IsStrike(r);
        var deco = new TextDecorationCollection();
        if (!has) deco.Add(TextDecorations.Strikethrough);
        if (IsUnderline(r)) deco.Add(TextDecorations.Underline);
        r.Selection.ApplyPropertyValue(Inline.TextDecorationsProperty, deco);
    }

    /// <summary>Уровень заголовка абзаца с курсором: 1, 2 или 0 (обычный текст).</summary>
    public static int HeadingLevel(RichTextBox r)
    {
        var p = r.Selection.Start.Paragraph;
        if (p == null) return 0;
        var size = p.ReadLocalValue(TextElement.FontSizeProperty);
        return size is double d ? (d == H1Size ? 1 : d == H2Size ? 2 : 0) : 0;
    }

    static bool IsHeading(RichTextBox r) => HeadingLevel(r) > 0;

    /// <summary>Заголовок 1/2 для выделенных абзацев; повторное нажатие возвращает обычный текст.</summary>
    public static void ToggleHeading(RichTextBox r, int level)
    {
        bool off = HeadingLevel(r) == level;
        foreach (var p in SelectedParagraphs(r))
        {
            if (off || level == 0)
            {
                p.ClearValue(TextElement.FontSizeProperty);
                p.ClearValue(TextElement.FontWeightProperty);
                p.ClearValue(Block.MarginProperty);
            }
            else
            {
                p.FontSize = level == 1 ? H1Size : H2Size;
                p.FontWeight = FontWeights.SemiBold;
                p.Margin = level == 1 ? new Thickness(0, 10, 0, 8) : new Thickness(0, 6, 0, 6);
            }
        }
    }

    static List<Paragraph> SelectedParagraphs(RichTextBox r)
    {
        var list = new List<Paragraph>();
        var start = r.Selection.Start.Paragraph;
        var end = r.Selection.End.Paragraph;
        if (start == null) return list;
        foreach (var p in AllParagraphs(r.Document.Blocks))
        {
            if (p == start) list.Add(p);
            else if (list.Count > 0 && list[^1] != end) list.Add(p);
            if (p == end) break;
        }
        if (list.Count == 0) list.Add(start);
        return list;
    }

    // ───────────── чек-лист ─────────────

    /// <summary>Фрагмент «☐ »/«☑ » в начале абзаца, если это пункт чек-листа.</summary>
    public static Run? BoxOf(Paragraph? p)
    {
        if (p?.Inlines.FirstInline is Run run && run.Text.Length >= 1 && (run.Text.StartsWith(Unchecked) || run.Text.StartsWith(Checked))) return run;
        return null;
    }

    public static bool IsDone(Run box) => box.Text.StartsWith(Checked);

    public static bool InChecklist(RichTextBox r) => BoxOf(r.Selection.Start.Paragraph) != null;

    /// <summary>Делает выделенные абзацы пунктами чек-листа или, если все уже пункты, обычным текстом.</summary>
    public static void ToggleChecklist(RichTextBox r)
    {
        var paras = SelectedParagraphs(r);
        bool allChecks = paras.All(p => BoxOf(p) != null);
        foreach (var p in paras)
        {
            var box = BoxOf(p);
            if (allChecks && box != null) RemoveBox(p, box);
            else if (box == null) AddBox(p);
        }
        if (paras.Count == 1 && BoxOf(paras[0]) is { } b && r.Selection.IsEmpty && r.CaretPosition.CompareTo(b.ContentEnd) < 0)
            r.CaretPosition = b.ContentEnd;
    }

    static Run AddBox(Paragraph p)
    {
        var box = new Run(Unchecked + BoxGap);
        if (p.Inlines.FirstInline is { } first) p.Inlines.InsertBefore(first, box); else p.Inlines.Add(box);
        return box;
    }

    static void RemoveBox(Paragraph p, Run box)
    {
        SetDone(p, box, false, animate: false);
        if (box.Text.Length > 2) box.Text = box.Text[2..];   // в фрагмент мог попасть набранный текст
        else p.Inlines.Remove(box);
    }

    /// <summary>Щелчок по квадратику: отметить или снять отметку.</summary>
    public static bool TryToggleAt(RichTextBox r, Point point)
    {
        var pos = r.GetPositionFromPoint(point, false);
        if (pos?.Paragraph is not { } p || BoxOf(p) is not { } box) return false;
        var glyphEnd = box.ContentStart.GetPositionAtOffset(1) ?? box.ContentEnd;
        if (pos.CompareTo(box.ContentStart) < 0 || pos.CompareTo(glyphEnd) > 0) return false;
        SetDone(p, box, !IsDone(box), animate: true);
        return true;
    }

    /// <summary>Отметка пункта: квадратик меняется, текст пункта плавно бледнеет и зачёркивается.</summary>
    public static void SetDone(Paragraph p, Run box, bool done, bool animate)
    {
        var glyph = done ? Checked : Unchecked;
        if (!box.Text.StartsWith(glyph)) box.Text = glyph + box.Text[1..];
        var text = ColorOf("TextBrush", Colors.Black);
        var sub = ColorOf("SubBrush", Colors.Gray);
        foreach (var run in AllInlines(p.Inlines).OfType<Run>())
        {
            if (run == box)
            {
                run.ClearValue(TextElement.ForegroundProperty);
                if (done) run.Foreground = new SolidColorBrush(ColorOf("AccentBrush", Colors.SeaGreen));
                continue;
            }
            var deco = new TextDecorationCollection((run.TextDecorations ?? new TextDecorationCollection()).Where(d => d.Location != TextDecorationLocation.Strikethrough));
            if (done) deco.Add(TextDecorations.Strikethrough);
            run.TextDecorations = deco;

            if (!animate || !Motion.Enabled)
            {
                if (done) run.Foreground = new SolidColorBrush(sub); else run.ClearValue(TextElement.ForegroundProperty);
                continue;
            }
            var brush = new SolidColorBrush(done ? text : sub);
            run.Foreground = brush;
            var anim = new ColorAnimation(done ? sub : text, TimeSpan.FromMilliseconds(200 * Motion.Factor))
                { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
            var target = run;
            anim.Completed += (_, _) =>
            {
                if (done) target.Foreground = new SolidColorBrush(sub);
                else target.ClearValue(TextElement.ForegroundProperty);
            };
            brush.BeginAnimation(SolidColorBrush.ColorProperty, anim);
        }
    }

    /// <summary>Заново красит отмеченные пункты (после загрузки и смены темы).</summary>
    public static void RestyleChecklist(FlowDocument doc, bool animate)
    {
        foreach (var p in AllParagraphs(doc.Blocks).ToList())
            if (BoxOf(p) is { } box) SetDone(p, box, IsDone(box), animate);
    }

    static Color ColorOf(string key, Color fallback) =>
        Application.Current?.TryFindResource(key) is SolidColorBrush b ? b.Color : fallback;

    /// <summary>
    /// Набранный сразу за квадратиком текст попадает в его фрагмент: выносим его в обычный фрагмент,
    /// иначе отметка пункта перерисовала бы и его. Возвращает true, если документ изменён.
    /// </summary>
    public static bool SplitTypedIntoBox(RichTextBox r)
    {
        bool changed = false;
        foreach (var p in AllParagraphs(r.Document.Blocks).ToList())
        {
            if (BoxOf(p) is not { } box || box.Text.Length <= 2) continue;
            var extra = box.Text[2..];
            bool caretHere = r.Selection.IsEmpty && r.CaretPosition.Paragraph == p;
            box.Text = box.Text[..2];
            var run = new Run(extra);
            p.Inlines.InsertAfter(box, run);
            if (IsDone(box)) SetDone(p, box, true, animate: false);
            if (caretHere) r.CaretPosition = run.ContentEnd;
            changed = true;
        }
        return changed;
    }

    /// <summary>Курсор не должен стоять перед квадратиком (Home, щелчок левее): ставим его сразу за ним.</summary>
    public static void KeepCaretAfterBox(RichTextBox r)
    {
        if (!r.Selection.IsEmpty || BoxOf(r.CaretPosition.Paragraph) is not { } box) return;
        if (r.CaretPosition.CompareTo(box.ContentEnd) < 0) r.CaretPosition = box.ContentEnd;
    }

    /// <summary>
    /// Enter в пункте чек-листа: новый пустой пункт; Enter в пустом пункте — выход из списка.
    /// Backspace сразу за квадратиком — пункт становится обычным абзацем. true — клавиша обработана.
    /// </summary>
    public static bool HandleKey(RichTextBox r, System.Windows.Input.Key key)
    {
        if (!r.Selection.IsEmpty || r.CaretPosition.Paragraph is not { } p || BoxOf(p) is not { } box) return false;
        var rest = new TextRange(box.ContentEnd, p.ContentEnd).Text;
        if (key == System.Windows.Input.Key.Back)
        {
            if (r.CaretPosition.CompareTo(box.ContentEnd) > 0) return false;
            RemoveBox(p, box);
            r.CaretPosition = p.ContentStart;
            return true;
        }
        if (key != System.Windows.Input.Key.Enter) return false;
        if (rest.Trim().Length == 0)
        {
            RemoveBox(p, box);
            r.CaretPosition = p.ContentStart;
            return true;
        }
        var next = r.CaretPosition.InsertParagraphBreak();
        if (next.Paragraph is { } np)
        {
            if (BoxOf(np) is { } copied) np.Inlines.Remove(copied);   // при разрыве в начале пункта квадратик уезжает вниз
            foreach (var run in AllInlines(np.Inlines).OfType<Run>())
            {
                run.ClearValue(TextElement.ForegroundProperty);
                run.TextDecorations = new TextDecorationCollection(run.TextDecorations?.Where(d => d.Location != TextDecorationLocation.Strikethrough) ?? Enumerable.Empty<TextDecoration>());
            }
            var nb = AddBox(np);
            if (BoxOf(p) == null) AddBox(p);
            r.CaretPosition = nb.ContentEnd;
        }
        return true;
    }


    // ───────────── копирование ─────────────

    /// <summary>
    /// Дополняет то, что кладёт в буфер обычное копирование: XamlPackage (в другую заметку — с картинками),
    /// картинку (мессенджеры, Paint) и HTML с картинками внутри (Word, почта, браузерные редакторы).
    /// </summary>
    public static void AugmentCopy(RichTextBox r, IDataObject data)
    {
        var sel = r.Selection;
        if (sel.IsEmpty) return;
        using (var ms = new MemoryStream())
        {
            sel.Save(ms, DataFormats.XamlPackage);
            data.SetData(DataFormats.XamlPackage, new MemoryStream(ms.ToArray()));
        }
        var images = ImagesIn(r.Document, sel.Start, sel.End);
        if (images.Count == 0) return;
        // картинку как рисунок — только если выделены одни картинки: иначе Discord и мессенджеры вставят её вместо текста
        // (текст и картинки вместе — «Копировать для Discord», Ctrl+Shift+C)
        bool textToo = PlainTextOf(sel).Length > 0;
        if (!textToo && images[0].Source is BitmapSource first)
        {
            data.SetData(DataFormats.Bitmap, first);
            data.SetData("PNG", new MemoryStream(Png(first)));
        }
        data.SetData(DataFormats.Html, ClipboardHtml(BuildHtml(r.Document, sel.Start, sel.End)));
    }

    static string PlainTextOf(TextRange r) => r.Text.Replace(Unchecked, "").Replace(Checked, "").Trim();

    public static List<Image> ImagesIn(FlowDocument doc, TextPointer start, TextPointer end)
    {
        var list = new List<Image>();
        foreach (var el in AllElements(doc.Blocks))
        {
            Image? img = el switch { BlockUIContainer { Child: Image b } => b, InlineUIContainer { Child: Image i } => i, _ => null };
            if (img == null) continue;
            if (el.ElementStart.CompareTo(start) >= 0 && el.ElementEnd.CompareTo(end) <= 0) list.Add(img);
            else if (el.ContentStart.CompareTo(start) >= 0 && el.ContentEnd.CompareTo(end) <= 0) list.Add(img);
        }
        return list;
    }

    /// <summary>Картинка под точкой (координаты относительно редактора) или null.</summary>
    public static Image? ImageAt(RichTextBox r, Point p)
    {
        Image? found = null;
        VisualTreeHelper.HitTest(r, null, res =>
        {
            DependencyObject? d = res.VisualHit;
            while (d != null && d != r)
            {
                if (d is Image img) { found = img; return HitTestResultBehavior.Stop; }
                d = VisualTreeHelper.GetParent(d);
            }
            return HitTestResultBehavior.Continue;
        }, new PointHitTestParameters(p));
        return found;
    }

    public static void CopyImage(Image img)
    {
        if (img.Source is not BitmapSource bmp) return;
        var data = new DataObject();
        data.SetData(DataFormats.Bitmap, bmp);
        data.SetData("PNG", new MemoryStream(Png(bmp)));
        Clipboard.SetDataObject(data, true);
    }

    public static bool RemoveImage(Image img)
    {
        switch (img.Parent)
        {
            case BlockUIContainer b: b.SiblingBlocks.Remove(b); return true;
            case InlineUIContainer i: i.SiblingInlines.Remove(i); return true;
            default: return false;
        }
    }

    public static byte[] Png(Image img) => img.Source is BitmapSource b ? Png(b) : Array.Empty<byte>();

    public static byte[] Png(BitmapSource bmp)
    {
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }

    /// <summary>HTML выделенного: абзацы с жирным/курсивом/подчёркнутым/зачёркнутым, заголовки, пункты списков, картинки (base64).</summary>
    static string BuildHtml(FlowDocument doc, TextPointer start, TextPointer end)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var el in AllElements(doc.Blocks))
        {
            if (el is BlockUIContainer { Child: Image bi })
            {
                if (el.ElementEnd.CompareTo(start) <= 0 || el.ElementStart.CompareTo(end) >= 0) continue;
                sb.Append("<p>").Append(ImgTag(bi)).Append("</p>");
                continue;
            }
            if (el is not Paragraph p) continue;
            if (p.ContentEnd.CompareTo(start) < 0 || p.ContentStart.CompareTo(end) > 0) continue;
            var level = p.ReadLocalValue(TextElement.FontSizeProperty) is double d ? (d == H1Size ? 1 : d == H2Size ? 2 : 0) : 0;
            string tag = level == 1 ? "h2" : level == 2 ? "h3" : "p";
            sb.Append('<').Append(tag).Append(" style=\"margin:0 0 8px 0\">");
            if (p.Parent is ListItem li)
                sb.Append(li.List?.MarkerStyle is TextMarkerStyle.Decimal ? (li.List.ListItems.ToList().IndexOf(li) + 1) + ". " : "• ");
            foreach (var inline in AllInlines(p.Inlines))
            {
                if (inline is InlineUIContainer { Child: Image ii }) { sb.Append(ImgTag(ii)); continue; }
                if (inline is not Run run) continue;
                var from = run.ContentStart.CompareTo(start) < 0 ? start : run.ContentStart;
                var to = run.ContentEnd.CompareTo(end) > 0 ? end : run.ContentEnd;
                if (from.CompareTo(to) >= 0) continue;
                var text = System.Net.WebUtility.HtmlEncode(new TextRange(from, to).Text);
                bool b = run.FontWeight >= FontWeights.SemiBold && level == 0;
                bool i = run.FontStyle == FontStyles.Italic;
                var deco = run.TextDecorations ?? new TextDecorationCollection();
                bool u = deco.Any(x => x.Location == TextDecorationLocation.Underline);
                bool s = deco.Any(x => x.Location == TextDecorationLocation.Strikethrough);
                if (b) sb.Append("<b>"); if (i) sb.Append("<i>"); if (u) sb.Append("<u>"); if (s) sb.Append("<s>");
                sb.Append(text);
                if (s) sb.Append("</s>"); if (u) sb.Append("</u>"); if (i) sb.Append("</i>"); if (b) sb.Append("</b>");
            }
            sb.Append("</").Append(tag).Append('>');
        }
        return sb.ToString();
    }

    static string ImgTag(Image img)
    {
        if (img.Source is not BitmapSource bmp) return "";
        int w = Math.Min(bmp.PixelWidth, 800);
        return $"<img width=\"{w}\" src=\"data:image/png;base64,{Convert.ToBase64String(Png(bmp))}\">";
    }

    /// <summary>Обёртка CF_HTML: заголовок со смещениями в байтах UTF-8, как требует буфер обмена Windows.</summary>
    static string ClipboardHtml(string fragment)
    {
        const string header = "Version:0.9\r\nStartHTML:{0:D10}\r\nEndHTML:{1:D10}\r\nStartFragment:{2:D10}\r\nEndFragment:{3:D10}\r\n";
        const string pre = "<html><head><meta charset=\"utf-8\"></head><body><!--StartFragment-->";
        const string post = "<!--EndFragment--></body></html>";
        var enc = System.Text.Encoding.UTF8;
        int headerLen = enc.GetByteCount(string.Format(header, 0, 0, 0, 0));
        int startHtml = headerLen;
        int startFrag = startHtml + enc.GetByteCount(pre);
        int endFrag = startFrag + enc.GetByteCount(fragment);
        int endHtml = endFrag + enc.GetByteCount(post);
        return string.Format(header, startHtml, endHtml, startFrag, endFrag) + pre + fragment + post;
    }


    // ───────────── для Discord ─────────────

    /// <summary>
    /// Текст в разметке Discord: **жирный**, *курсив*, __подчёркнутый__, ~~зачёркнутый~~, «# »/«## » для заголовков,
    /// «- »/«1. » для списков; квадратики чек-листа остаются как есть. Картинки пропускаются (они идут отдельно).
    /// </summary>
    public static string ToDiscord(FlowDocument doc, TextPointer start, TextPointer end)
    {
        var lines = new List<string>();
        foreach (var el in AllElements(doc.Blocks))
        {
            if (el is not Paragraph p) continue;
            if (p.ContentEnd.CompareTo(start) < 0 || p.ContentStart.CompareTo(end) > 0) continue;
            int level = p.ReadLocalValue(TextElement.FontSizeProperty) is double d ? (d == H1Size ? 1 : d == H2Size ? 2 : 0) : 0;

            var segs = new List<(string Text, bool B, bool I, bool U, bool S)>();
            foreach (var run in AllInlines(p.Inlines).OfType<Run>())
            {
                var from = run.ContentStart.CompareTo(start) < 0 ? start : run.ContentStart;
                var to = run.ContentEnd.CompareTo(end) > 0 ? end : run.ContentEnd;
                if (from.CompareTo(to) >= 0) continue;
                var text = new TextRange(from, to).Text;
                if (text.Length == 0) continue;
                var deco = run.TextDecorations ?? new TextDecorationCollection();
                bool isBox = run == BoxOf(p);
                var seg = (Text: text,
                           B: !isBox && level == 0 && run.FontWeight >= FontWeights.SemiBold,
                           I: !isBox && run.FontStyle == FontStyles.Italic,
                           U: !isBox && deco.Any(x => x.Location == TextDecorationLocation.Underline),
                           S: !isBox && deco.Any(x => x.Location == TextDecorationLocation.Strikethrough));
                if (segs.Count > 0 && segs[^1].B == seg.B && segs[^1].I == seg.I && segs[^1].U == seg.U && segs[^1].S == seg.S)
                    segs[^1] = (segs[^1].Text + seg.Text, seg.B, seg.I, seg.U, seg.S);   // соседние куски с тем же оформлением — одним
                else segs.Add(seg);
            }

            var sb = new System.Text.StringBuilder();
            if (level == 1) sb.Append("# ");
            else if (level == 2) sb.Append("## ");
            if (p.Parent is ListItem li)
            {
                int depth = 0;
                for (var anc = li.List?.Parent; anc != null; anc = (anc as TextElement)?.Parent) if (anc is ListItem) depth++;
                sb.Append(new string(' ', depth * 2));
                sb.Append(li.List?.MarkerStyle is TextMarkerStyle.Decimal ? (li.List.ListItems.ToList().IndexOf(li) + 1) + ". " : "- ");
            }
            foreach (var s in segs) sb.Append(Wrap(s.Text, s.B, s.I, s.U, s.S));
            lines.Add(sb.ToString().TrimEnd());
        }
        // не больше одной пустой строки подряд, без пустых строк по краям
        var outLines = new List<string>();
        foreach (var l in lines)
        {
            if (l.Length == 0 && (outLines.Count == 0 || outLines[^1].Length == 0)) continue;
            outLines.Add(l);
        }
        while (outLines.Count > 0 && outLines[^1].Length == 0) outLines.RemoveAt(outLines.Count - 1);
        return string.Join("\n", outLines);
    }

    /// <summary>Оборачивает текст метками оформления; пробелы по краям остаются снаружи (иначе Discord метки не поймёт).</summary>
    static string Wrap(string text, bool b, bool i, bool u, bool s)
    {
        var esc = EscapeDiscord(text);
        if (!(b || i || u || s)) return esc;
        int l = 0, r = esc.Length;
        while (l < r && char.IsWhiteSpace(esc[l])) l++;
        while (r > l && char.IsWhiteSpace(esc[r - 1])) r--;
        if (l == r) return esc;
        string open = (s ? "~~" : "") + (u ? "__" : "") + (b ? "**" : "") + (i ? "*" : "");
        string close = (i ? "*" : "") + (b ? "**" : "") + (u ? "__" : "") + (s ? "~~" : "");
        return esc[..l] + open + esc[l..r] + close + esc[r..];
    }

    /// <summary>Символы разметки в обычном тексте экранируются, чтобы Discord показал их как есть.</summary>
    static string EscapeDiscord(string text)
    {
        var sb = new System.Text.StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (c is '*' or '_' or '~' or '`' or '|' or '\\') sb.Append('\\');
            sb.Append(c);
        }
        return sb.ToString();
    }

    public static List<BitmapSource> Bitmaps(IEnumerable<Image> images) =>
        images.Select(i => i.Source).OfType<BitmapSource>().ToList();

    // ───────────── картинки ─────────────

    public static readonly string[] ImageExtensions = { ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp" };

    /// <summary>Картинка для вставки: уменьшается до 1600 px по большей стороне, хранится как PNG внутри заметки.</summary>
    public static BitmapSource Prepare(BitmapSource src)
    {
        BitmapSource bmp = src;
        int side = Math.Max(src.PixelWidth, src.PixelHeight);
        if (side > MaxImageSide)
        {
            double k = (double)MaxImageSide / side;
            bmp = new TransformedBitmap(src, new ScaleTransform(k, k));
        }
        if (bmp.Format != PixelFormats.Bgra32 && bmp.Format != PixelFormats.Bgr32)
            bmp = new FormatConvertedBitmap(bmp, PixelFormats.Bgra32, null, 0);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        var ms = new MemoryStream();
        enc.Save(ms);
        ms.Position = 0;
        var img = new BitmapImage();
        img.BeginInit();
        img.CacheOption = BitmapCacheOption.OnLoad;
        img.StreamSource = ms;
        img.EndInit();
        img.Freeze();
        return img;
    }

    public static BitmapSource? LoadFile(string path)
    {
        try
        {
            var img = new BitmapImage();
            img.BeginInit();
            img.CacheOption = BitmapCacheOption.OnLoad;
            img.UriSource = new Uri(path);
            img.EndInit();
            img.Freeze();
            return Prepare(img);
        }
        catch (Exception e)
        {
            AppLog.Write($"Заметки: не открыта картинка {path}: {e.Message}");
            return null;
        }
    }

    /// <summary>Картинка из буфера обмена: сначала PNG (сохраняет прозрачность), затем обычный рисунок.</summary>
    public static BitmapSource? FromClipboard(IDataObject data)
    {
        try
        {
            if (data.GetDataPresent("PNG") && data.GetData("PNG") is Stream png)
            {
                var img = new BitmapImage();
                img.BeginInit();
                img.CacheOption = BitmapCacheOption.OnLoad;
                img.StreamSource = png;
                img.EndInit();
                img.Freeze();
                return Prepare(img);
            }
            if (data.GetDataPresent(DataFormats.Bitmap) && data.GetData(DataFormats.Bitmap) is BitmapSource bs) return Prepare(bs);
            if (data.GetDataPresent(DataFormats.FileDrop) && data.GetData(DataFormats.FileDrop) is string[] files)
            {
                var file = files.FirstOrDefault(f => ImageExtensions.Contains(Path.GetExtension(f).ToLowerInvariant()));
                if (file != null) return LoadFile(file);
            }
        }
        catch (Exception e) { AppLog.Write("Заметки: картинка из буфера не прочитана: " + e.Message); }
        return null;
    }

    public static bool HasImage(IDataObject data) =>
        data.GetDataPresent("PNG") || data.GetDataPresent(DataFormats.Bitmap) ||
        (data.GetDataPresent(DataFormats.FileDrop) && data.GetData(DataFormats.FileDrop) is string[] f &&
         f.Any(x => ImageExtensions.Contains(Path.GetExtension(x).ToLowerInvariant())));

    /// <summary>Вставляет картинку отдельным блоком после абзаца с курсором (пустой абзац заменяется) и плавно её показывает.</summary>
    public static void InsertImage(RichTextBox r, BitmapSource bmp)
    {
        var img = new Image { Source = bmp };
        StyleImage(img);
        var block = new BlockUIContainer(img) { Margin = new Thickness(0, 4, 0, 12) };
        var p = r.CaretPosition.Paragraph;
        if (p == null) r.Document.Blocks.Add(block);
        else
        {
            bool empty = new TextRange(p.ContentStart, p.ContentEnd).Text.Length == 0;
            p.SiblingBlocks.InsertAfter(p, block);
            if (empty && p.SiblingBlocks.Count > 1) p.SiblingBlocks.Remove(p);
        }
        // после картинки — абзац для продолжения текста
        Paragraph after;
        if (block.NextBlock is Paragraph np) after = np;
        else { after = new Paragraph(); block.SiblingBlocks.InsertAfter(block, after); }
        r.CaretPosition = after.ContentStart;
        Motion.FadeInNow(img, dy: 6, ms: 220);
    }

    static void StyleImage(Image img)
    {
        img.Stretch = Stretch.Uniform;
        img.StretchDirection = StretchDirection.DownOnly;
        img.HorizontalAlignment = HorizontalAlignment.Left;
        img.MaxHeight = 900;
        img.Cursor = System.Windows.Input.Cursors.Arrow;
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
    }
}

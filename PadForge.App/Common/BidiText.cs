using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;

namespace PadForge.Common
{
    /// <summary>
    /// Text and tooltips that keep a Latin name and its bracketed note
    /// together in a right-to-left paragraph (#505).
    ///
    /// <para>WPF's bidi pass has no bracket-pair rule (Unicode's N0): its
    /// ResolveNeutrals gives a bracket the direction of the strong text on
    /// both sides, or else the paragraph's. In "Igor Budzhak (MIT)" followed
    /// by Arabic, the opening bracket sits between two Latin letters and stays
    /// left to right, while the closing one sits between Latin and Arabic,
    /// takes the paragraph's direction, and is drawn mirrored on the far side
    /// of the name: "(Igor Budzhak (MIT". Drawn unwrapped, the translations
    /// carried 96 such pairs in Arabic, 41 in Persian, 111 in Urdu and 133 in
    /// Central Kurdish, most of them in the About page's credits.</para>
    ///
    /// <para>A Unicode direction mark after each bracket is the textbook fix,
    /// and the translation rules keep invisible characters out of every
    /// string. Each Latin stretch that holds a bracket pair goes into a Run of
    /// its own with FlowDirection LeftToRight instead, an embedding that keeps
    /// both brackets inside it. In a left-to-right paragraph the embedding
    /// changes nothing, so the Inlines need no rebuilding when the window's
    /// direction flips. Text with nothing to wrap stays plain Text.</para>
    ///
    /// <para>A name that begins with a number goes into such a Run too.
    /// Unicode gives a number the direction of the Latin letters before it
    /// (rule W7), and where none stand before it the number goes its own way:
    /// WPF draws "360 Controller" in an Arabic or Hebrew line as
    /// "Controller 360". A name that begins with a letter, such as
    /// "WH-1000XM5.txt", holds together by itself.</para>
    ///
    /// <para>Bind these in place of Text and ToolTip. New Inlines cost a
    /// laid-out TextBlock the binding on its Text, and the next value, such
    /// as the one a language switch sends, would never arrive. A binding on
    /// this property is untouched by the Inlines. <see cref="TextDirection"/>
    /// does the same for text bound the ordinary way.</para>
    /// </summary>
    public static class BidiText
    {
        public static readonly DependencyProperty TextProperty =
            DependencyProperty.RegisterAttached("Text", typeof(string), typeof(BidiText),
                new PropertyMetadata(null, OnTextChanged));

        public static void SetText(DependencyObject obj, string value) => obj.SetValue(TextProperty, value);
        public static string GetText(DependencyObject obj) => (string)obj.GetValue(TextProperty);

        /// <summary>A tooltip drawn as a TextBlock that carries <see cref="TextProperty"/>.
        /// The tooltip template's own TextBlock style still wraps it.</summary>
        public static readonly DependencyProperty ToolTipProperty =
            DependencyProperty.RegisterAttached("ToolTip", typeof(string), typeof(BidiText),
                new PropertyMetadata(null, OnToolTipChanged));

        public static void SetToolTip(DependencyObject obj, string value) => obj.SetValue(ToolTipProperty, value);
        public static string GetToolTip(DependencyObject obj) => (string)obj.GetValue(ToolTipProperty);

        private static void OnTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not TextBlock block)
                return;
            string text = (string)e.NewValue ?? string.Empty;
            var pieces = Split(text);
            if (pieces.TrueForAll(p => !p.LeftToRight))
            {
                block.Text = text;
                return;
            }
            block.Inlines.Clear();
            foreach (var (piece, leftToRight) in pieces)
            {
                var run = new Run(piece);
                if (leftToRight)
                    run.FlowDirection = FlowDirection.LeftToRight;
                block.Inlines.Add(run);
            }
        }

        private static void OnToolTipChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not FrameworkElement element)
                return;
            string text = (string)e.NewValue;
            if (string.IsNullOrEmpty(text))
            {
                element.ToolTip = null;
                return;
            }
            if (element.ToolTip is not TextBlock block)
            {
                block = new TextBlock();
                element.ToolTip = block;
            }
            SetText(block, text);
        }

        /// <summary>The text cut into pieces, each flagged when it goes into a
        /// left-to-right Run. A stretch with no right-to-left letter in it is
        /// cut at each bracket whose partner lies outside it: that bracket
        /// belongs to a parenthetical holding right-to-left text, and the
        /// paragraph draws it correctly. A piece that then holds a bracket goes
        /// into the Run, from its first left-to-right letter, digit or opening
        /// bracket to its last letter, digit or closing bracket. In text with
        /// right-to-left letters, a name that begins with a number goes into
        /// one without a bracket. Latin text alone is turned as a whole by
        /// <see cref="TextDirection"/>.</summary>
        internal static List<(string Text, bool LeftToRight)> Split(string text)
        {
            var pieces = new List<(string, bool)>();
            if (string.IsNullOrEmpty(text))
                return pieces;

            bool mixed = HasRightToLeftLetter(text);
            int done = 0;
            int i = 0;
            while (i < text.Length)
            {
                if (IsRightToLeftLetter(text[i]))
                {
                    i++;
                    continue;
                }
                int start = i;
                while (i < text.Length && !IsRightToLeftLetter(text[i]))
                    i++;

                var cuts = new SortedSet<int>();
                var open = new Stack<int>();
                for (int k = start; k < i; k++)
                {
                    if (IsOpening(text[k]))
                        open.Push(k);
                    else if (IsClosing(text[k]))
                    {
                        if (open.Count > 0)
                            open.Pop();
                        else
                            cuts.Add(k);
                    }
                }
                foreach (int k in open)
                    cuts.Add(k);
                cuts.Add(i);

                int from = start;
                foreach (int cut in cuts)
                {
                    Wrap(text, from, cut - 1, mixed, pieces, ref done);
                    from = cut + 1;
                }
            }
            if (done < text.Length)
                pieces.Add((text.Substring(done), false));
            return pieces;
        }

        /// <summary>Adds text[first..last] as a left-to-right piece when it
        /// holds a bracket, narrowed to its first left-to-right letter, digit
        /// or opening bracket and its last letter, digit or closing bracket,
        /// with the text before it as a plain piece. Without a bracket it adds
        /// the name that begins with a number, if the text is
        /// <paramref name="mixed"/> with right-to-left letters.</summary>
        private static void Wrap(string text, int first, int last, bool mixed, List<(string, bool)> pieces, ref int done)
        {
            while (first <= last && !IsLeftToRight(text[first]) && !IsOpening(text[first]))
                first++;
            while (last >= first && !IsLeftToRight(text[last]) && !IsClosing(text[last]))
                last--;
            bool bracket = false;
            for (int k = first; k <= last && !bracket; k++)
                bracket = IsOpening(text[k]);
            if (!bracket && !(mixed && FindNumberedName(text, ref first, ref last)))
                return;
            if (first > done)
                pieces.Add((text.Substring(done, first - done), false));
            pieces.Add((text.Substring(first, last - first + 1), true));
            done = last + 1;
        }

        /// <summary>Narrows text[first..last], which holds no bracket and no
        /// right-to-left letter, to the name in it that the line would draw
        /// with its number on the other side. The name ends before the next
        /// comma or full stop, with the numbers in it: WPF draws one after a Run
        /// in the line's direction. It begins with the first number where it is
        /// a file's, as in "64 Audio U12t.txt", and where that number and a
        /// space stand before a name (<see cref="IsNumberBeforeName"/>), as in
        /// "360 Controller". Otherwise it begins with the word that has the
        /// first letter, as in "64-bit Windows 11". Numbers with their units,
        /// such as "1920 x 1080", keep the line's order. False when there is no
        /// such name.</summary>
        private static bool FindNumberedName(string text, ref int first, ref int last)
        {
            while (first <= last && !IsLeftToRight(text[first]))
                first++;
            int letter = first;
            while (letter <= last && !char.IsLetter(text[letter]))
                letter++;
            if (letter > last || letter == first)
                return false;

            int end = letter;
            while (end < last && !(Stops.Contains(text[end]) && char.IsWhiteSpace(text[end + 1])))
                end++;
            while (!IsLeftToRight(text[end]))
                end--;
            if (!EndsInAnExtension(text, first, end) && !IsNumberBeforeName(text, first, letter, end))
            {
                int start = letter;
                while (start > first && !char.IsWhiteSpace(text[start - 1]))
                    start--;
                while (!IsLeftToRight(text[start]))
                    start++;
                first = start;
            }
            last = end;

            // A digit right before the letter stays with it, and so does one
            // sign between two digits.
            for (int k = first; k < letter; k++)
            {
                if (!IsOfNumber(text, k))
                    return true;
            }
            return false;
        }

        /// <summary>Whether text[at], with a digit or a letter on either side,
        /// is a digit or the one sign between two, as in "7.1" and
        /// "2027-01-01".</summary>
        private static bool IsOfNumber(string text, int at) => char.IsDigit(text[at])
            || "+-.,:/".Contains(text[at]) && char.IsDigit(text[at - 1]) && char.IsDigit(text[at + 1]);

        /// <summary>Whether text[first..last], whose first letter is at
        /// <paramref name="letter"/>, is a number, a space and a name, as in
        /// "360 Controller". The name's first word has a capital, then small
        /// letters, and three letters at the least, which most units and "HID"
        /// have not. A year before a name is none of it: "2021 Jan
        /// Schmidt".</summary>
        private static bool IsNumberBeforeName(string text, int first, int letter, int last)
        {
            int space = letter;
            while (space > first && char.IsWhiteSpace(text[space - 1]))
                space--;
            for (int k = first; k < space; k++)
            {
                if (!IsOfNumber(text, k))
                    return false;
            }
            int end = letter;
            while (end <= last && char.IsLetter(text[end]))
                end++;
            if (space == letter || end - letter < 3 || !char.IsUpper(text[letter]) || !char.IsLower(text[letter + 1]))
                return false;
            ReadOnlySpan<char> number = text.AsSpan(first, space - first), word = text.AsSpan(letter, end - letter);
            if (number.Length == 4 && (number.StartsWith("19") || number.StartsWith("20")) && char.IsDigit(number[2]) && char.IsDigit(number[3]))
                return false;
            foreach (string unit in CapitalUnits)
            {
                if (word.SequenceEqual(unit))
                    return false;
            }
            return true;
        }

        // The units that look like a name's first word.
        private static readonly string[] CapitalUnits = { "Kbit", "Mbit", "Gbit", "Kbps", "Mbps", "Gbps", "KiB", "MiB", "GiB", "TiB" };

        // The marks that end a part of a sentence, the Arabic comma, semicolon
        // and question mark and the Urdu full stop among them.
        private const string Stops = ".,;:!?\u060C\u061B\u061F\u06D4";

        /// <summary>Whether text[first..last] ends in a file's extension: a
        /// point inside a word, then one to five letters and digits with a
        /// letter among them.</summary>
        private static bool EndsInAnExtension(string text, int first, int last)
        {
            bool letter = false;
            int dot = last;
            for (; dot > first && char.IsLetterOrDigit(text[dot]); dot--)
                letter |= char.IsLetter(text[dot]);
            return letter && last - dot <= 5 && dot > first && text[dot] == '.' && !char.IsWhiteSpace(text[dot - 1]);
        }

        /// <summary>True when right-to-left text without a bracket holds a name
        /// that <see cref="Split"/> puts into a Run. It makes nothing, so text
        /// that changes many times a second can ask.</summary>
        internal static bool HoldsNumberedName(string text)
        {
            for (int i = 0; i < text.Length; i++)
            {
                int first = i;
                while (i < text.Length && !IsRightToLeftLetter(text[i]))
                    i++;
                int last = i - 1;
                if (last >= first && FindNumberedName(text, ref first, ref last))
                    return true;
            }
            return false;
        }

        private static bool HasRightToLeftLetter(string text)
        {
            foreach (char c in text)
            {
                if (IsRightToLeftLetter(c))
                    return true;
            }
            return false;
        }

        private static bool IsOpening(char c) => c == '(' || c == '[' || c == '{';

        private static bool IsClosing(char c) => c == ')' || c == ']' || c == '}';

        /// <summary>The Hebrew, Arabic, Syriac, Thaana, N'Ko, Samaritan and
        /// Mandaic blocks and their presentation forms.</summary>
        private static bool InRightToLeftBlock(char c) =>
            (c >= '\u0590' && c <= '\u08FF') || (c >= '\uFB1D' && c <= '\uFDFF') || (c >= '\uFE70' && c <= '\uFEFF');

        private static bool IsRightToLeftLetter(char c) => InRightToLeftBlock(c) && char.IsLetter(c);

        private static bool IsLeftToRight(char c) => char.IsLetterOrDigit(c) && !InRightToLeftBlock(c);
    }
}

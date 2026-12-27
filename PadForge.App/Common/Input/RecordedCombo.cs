using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using PadForge.Engine;
using PadForge.Engine.Common.Mapping;
using PadForge.Engine.Data;
using PadForge.ViewModels;

namespace PadForge.Common.Input
{
    /// <summary>
    /// The combination a recorder keeps while buttons are held and let go:
    /// what was held together, until another input joins it. Letting the
    /// buttons go one after another takes none out, and the first press after
    /// the last one is up starts a new combination. A hat is one input
    /// whichever way it points, and is kept as it was held longest: a thumb
    /// crosses a diagonal on its way to a direction, and rolls off a diagonal
    /// over one of its halves.
    /// </summary>
    internal sealed class RecordedCombo<T>
    {
        private readonly Func<T, T, bool> _sameInput;
        private readonly Func<T, int> _angleOf;
        private List<T> _kept = new();
        private bool _allUp = true;

        /// <summary>The looks at which a hat of the combination, by its place
        /// there, was held in a direction.</summary>
        private readonly Dictionary<(int Place, int Angle), int> _looks = new();

        /// <param name="sameInput">Whether two inputs are the same one, a hat
        /// whichever way it points.</param>
        /// <param name="angleOf">A hat's direction in centidegrees, and -1 for
        /// any other input.</param>
        public RecordedCombo(Func<T, T, bool> sameInput, Func<T, int> angleOf) => (_sameInput, _angleOf) = (sameInput, angleOf);

        /// <summary>Takes what is held now and returns the
        /// combination.</summary>
        public List<T> Look(List<T> held)
        {
            if (held.Count > 0 && (_allUp || !held.TrueForAll(h => _kept.Exists(k => _sameInput(h, k)))))
            {
                _kept = new List<T>(held);
                _looks.Clear();
            }
            foreach (var input in held)
            {
                int angle = _angleOf(input);
                if (angle < 0) continue;
                int place = _kept.FindIndex(k => _sameInput(input, k));
                int looks = _looks[(place, angle)] = _looks.GetValueOrDefault((place, angle)) + 1;
                int kept = _angleOf(_kept[place]), longest = _looks.GetValueOrDefault((place, kept));
                // Of two held as long the later one is meant, and a diagonal
                // before either of its halves.
                if (looks > longest || (looks == longest && (IsDiagonal(angle) || !IsDiagonal(kept)))) _kept[place] = input;
            }
            _allUp = held.Count == 0;
            return _kept;
        }

        private static bool IsDiagonal(int angle) => angle % 9000 is > 2250 and < 6750;
    }

    /// <summary>
    /// The one recording that runs. There are six recorders: the rows and the
    /// buttons beside the pickers, a macro's trigger, a letter of its formula,
    /// the axis of its step, a profile's shortcut and a plugin's input. All of
    /// them read the same devices, and two at once would take one press for
    /// both. They run on the interface's thread.
    /// </summary>
    internal static class OneRecording
    {
        [ThreadStatic] private static Action _end;

        /// <summary>Ends the recording of another recorder and keeps
        /// <paramref name="end"/>, which ends the one that starts now. It is
        /// called again after its recording has ended by itself, and does
        /// nothing then.</summary>
        internal static void Begin(Action end)
        {
            var other = _end;
            _end = end;
            if (other != null && other != end) other();
        }

        /// <summary>Ends the recording that runs, if one does.</summary>
        internal static void End()
        {
            var end = _end;
            _end = null;
            end?.Invoke();
        }
    }

    /// <summary>
    /// A connected mouse is an input device too, and a click on what works a
    /// recording, such as Stop, is none of the inputs to record. Every
    /// recorder asks here, and only while a mouse holds the button that
    /// clicks.
    /// </summary>
    internal static class RecordedClick
    {
        /// <summary>Whether Windows has a mouse's left and right button
        /// swapped.</summary>
        internal static Func<bool> Swapped = () => SystemParameters.SwapButtons;

        /// <summary>The button of a mouse's input state that clicks: the left
        /// one, or with the two swapped in Windows the right one. A state has
        /// each button as the mouse has it.</summary>
        internal static int Button => Swapped() ? 2 : 0;

        /// <summary>Whether the pointer is on what works the recording of a
        /// row.</summary>
        internal static Func<object, bool> IsOnAButtonOf = row => IsOn(Mouse.DirectlyOver as DependencyObject, row);

        /// <summary>Whether a click on <paramref name="at"/> works the
        /// recording of <paramref name="row"/>: a button, a list's box or
        /// what shows a hand, when it is the row's or one of its inputs'. What
        /// an open list holds counts for every row.</summary>
        internal static bool IsOn(DependencyObject at, object row)
        {
            if (at == null) return false;
            // An open list is a window of its own, with no button above its
            // items.
            if (PresentationSource.FromDependencyObject(at) is { RootVisual: not Window }) return true;
            for (; at != null; at = at is Visual or Visual3D ? VisualTreeHelper.GetParent(at) : LogicalTreeHelper.GetParent(at))
                if (at is ButtonBase or ComboBox || (at is FrameworkElement part && part.Cursor == Cursors.Hand))
                    return BelongsTo(((FrameworkElement)at).DataContext, row);
            return false;
        }

        /// <summary>The X of a trigger's input belongs to its macro, a control
        /// of the on-screen keyboard to its menu, and a row of the list, a
        /// source and a cell to their controller.</summary>
        private static bool BelongsTo(object context, object row) => ReferenceEquals(context, row) || row switch
        {
            MacroItem => context is MacroTriggerInputItem,
            MenuEditorItem => context is KeyboardInputRow,
            PadViewModel => context is MappingItem or MappingSourceItem or RowCell,
            _ => false,
        };

        /// <summary>Whether a button a device holds is a mouse's click on what
        /// works the recording of <paramref name="row"/>.</summary>
        internal static bool Is(UserDevice device, int button, object row)
            => device.IsMouse && button == Button && IsOnAButtonOf(row);

        /// <summary>Keeps a mouse's click on what works the recording of one
        /// of <paramref name="rows"/> out of it until the button is up again,
        /// by counting it as held in <paramref name="before"/>. A click that
        /// was held as the recording began counts once it is up.</summary>
        internal static void TakeOut(UserDevice device, bool[] before, bool[] now, params object[] rows)
        {
            if (!device.IsMouse) return;
            int click = Button;
            if (!now[click]) before[click] = false;
            else if (!before[click]) before[click] = Array.Exists(rows, row => row != null && IsOnAButtonOf(row));
        }
    }

    internal static class RecordedAny
    {
        /// <summary>Whether a held button is its device's "any" button beside
        /// the button of what was said, written or read, which is the input. A
        /// phrase holds Any Phrase with its own button, a chat command Any
        /// Command, and a tag Any NFC Tag.</summary>
        internal static bool IsBesideItsOwn(UserDevice device, bool[] buttons, int button)
            => device != null
               && button == (device.CapType is InputDeviceType.Microphone or InputDeviceType.TwitchChat or InputDeviceType.Nfc ? 0
                   : device.HasVoicePhrases ? SourceCoercion.VoicePhraseButtonBase : -1)
               && Array.IndexOf(buttons, true, button + 1) > button;
    }
}

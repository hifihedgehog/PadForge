using System.Globalization;
using PadForge.Engine.Common;
using PadForge.Resources.Strings;
using PadForge.ViewModels;

namespace PadForge.Services.RemotePlay.Watch
{
    /// <summary>
    /// The output of this PC that another one is heard on, and how the user wants
    /// to hear it there. Each output keeps its own settings, so with another one
    /// its own come up. Everything runs on the interface's thread.
    /// </summary>
    public sealed class WatchOutput : FiniteObservableObject
    {
        private readonly WatchOutputs _outputs;
        private string _id = string.Empty, _name = string.Empty;
        private int _channels;
        private bool _keeps;

        internal WatchOutput(WatchOutputs outputs)
        {
            _outputs = outputs;
            _outputs.Changed += Follow;
            Shape.Changed += Keep;
        }

        /// <summary>The settings of this output. What the user changes in them is
        /// heard at once.</summary>
        public SoundShapeViewModel Shape { get; } = new();

        /// <summary>A sound has come, so there is an output to have
        /// settings.</summary>
        public bool IsKnown => _id.Length > 0;

        /// <summary>Crossfeed is for the two ears of a headphone.</summary>
        public bool IsStereo => _channels <= 2;

        /// <summary>Whose settings they are.</summary>
        public string Title => IsKnown
            ? string.Format(CultureInfo.CurrentCulture, Strings.Instance.Watch_Output_Format, _name)
            : Strings.Instance.Watch_Output_None;

        /// <summary>The settings of this output are others now, here or in another
        /// window.</summary>
        internal event Action Reshaped;

        /// <summary>The speaker that is open now. A closed one changes nothing, so
        /// the last output's settings can still be read and changed.</summary>
        internal void Take(string id, string name, int channels)
        {
            if (string.IsNullOrEmpty(id)) return;
            bool another = !Is(id);
            (_id, _name, _channels) = (id, ShownText.Clean(name), channels);
            if (another) Shape.Shape = _outputs.ShapeOf(id);
            OnPropertyChanged(nameof(IsKnown));
            OnPropertyChanged(nameof(IsStereo));
            RefreshText();
        }

        internal void RefreshText() => OnPropertyChanged(nameof(Title));

        /// <summary>The window closes.</summary>
        internal void End() => _outputs.Changed -= Follow;

        private void Keep()
        {
            if (!IsKnown) return;
            _keeps = true;
            try { _outputs.Keep(_id, _name, Shape.Shape); }
            finally { _keeps = false; }
        }

        private void Follow(string id)
        {
            if (!IsKnown || id != null && !Is(id)) return;
            if (!_keeps) Shape.Shape = _outputs.ShapeOf(_id);
            Reshaped?.Invoke();
        }

        private bool Is(string id) => string.Equals(id, _id, StringComparison.OrdinalIgnoreCase);
    }
}

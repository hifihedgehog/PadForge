using System;
using System.Globalization;
using System.Windows.Data;
using PadForge.Common.Input;
using PadForge.Resources.Strings;

namespace PadForge.Converters
{
    /// <summary>
    /// The time between two passes beside a custom polling rate's box, as
    /// the box is typed in: the typed rate's while it is a whole rate the
    /// loop runs at (60 to 10000), the box's own value otherwise, which it
    /// takes when it loses focus. "0.667 ms" for 1500. The values are the
    /// box's text, then its value.
    /// </summary>
    public sealed class PollingRateMsConverter : IMultiValueConverter
    {
        public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        {
            int hz = TypedRate(values?.Length > 0 ? values[0] as string : null)
                ?? (values?.Length > 1 ? HeldRate(values[1]) : null)
                ?? InputManager.DefaultPollingRateHz;
            return PollingRateLevels.MsText(hz, CultureInfo.CurrentCulture) + " " + Strings.Instance.Common_Ms;
        }

        /// <summary>The rate typed, or null for text that is none the loop
        /// runs at.</summary>
        internal static int? TypedRate(string text)
            => int.TryParse(text, NumberStyles.Integer | NumberStyles.AllowThousands, CultureInfo.CurrentCulture, out int hz)
                && hz >= InputManager.MinPollingRateHz && hz <= InputManager.MaxPollingRateHz ? hz : null;

        private static int? HeldRate(object value) => value switch
        {
            int i => Math.Clamp(i, InputManager.MinPollingRateHz, InputManager.MaxPollingRateHz),
            double d when double.IsFinite(d) => Math.Clamp((int)Math.Round(d), InputManager.MinPollingRateHz, InputManager.MaxPollingRateHz),
            _ => null,
        };

        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }
}

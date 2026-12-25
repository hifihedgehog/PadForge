using System;
using System.Globalization;
using System.Reflection;
using PadForge.Engine;
using PadForge.Engine.Common.Mapping;
using PadForge.Engine.Data;
using PadForge.Services;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>The two leans of a Wii Balance Board, read with the calibration
    /// of five boards as each one stores it (wiibrew.org, Wii Balance Board,
    /// Sample Calibration). A corner counts from a zero of its own, so the ratio
    /// of the counts leaned with nobody on the board and hardly moved when all
    /// the weight went from one side to the other.</summary>
    [Collection("SettingsManagerStatics")]
    public sealed class BalanceBoardLeanTests : IDisposable
    {
        private readonly Func<string, float[]> _provider = SourceCoercion.BalanceCalibrationProvider;

        public void Dispose() => SourceCoercion.BalanceCalibrationProvider = _provider;

        // The counts at 0, 17 and 34 kg, each for the top right, bottom right,
        // top left and bottom left corner.
        public static TheoryData<string> Boards() => new()
        {
            "07C33CF8048C296B 0ED243840B3A3069 15E94A1011EF376E", // Australian
            "4DA9427B4C233658 5436496D53093D1C 5AC9506659FC43EF", // Finnish
            "07BC118B06BA4652 0E6E18790D5D4D4C 152E1F7114075451", // US
            "49690C670AA44AB6 507C133D116D51A6 57871A17183F589E", // Japanese
            "136613F20BF64891 1A5F1AA312DD4F48 215A216219CE560F", // Japanese
        };

        /// <summary>The program's own reading of the calibration.</summary>
        private static void Calibrate(string board)
        {
            var parse = typeof(InputService).GetMethod("ParseBalanceCalibrationHex", BindingFlags.NonPublic | BindingFlags.Static);
            var calibration = (float[])parse.Invoke(null, new object[] { board.Replace(" ", "") });
            Assert.NotNull(calibration);
            SourceCoercion.BalanceCalibrationProvider = _ => calibration;
        }

        /// <summary>What the board sends with these kilograms on its corners,
        /// on the axes SDL hands the corners over on (SDL_hidapi_wii.c,
        /// HandleBalanceBoardData).</summary>
        internal static CustomInputState Standing(string board, float topLeft, float topRight, float bottomLeft, float bottomRight)
        {
            string hex = board.Replace(" ", "");
            int At(int row, int sensor) => int.Parse(hex.AsSpan((row * 4 + sensor) * 4, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            int Count(int sensor, float kg)
            {
                int row = kg < 17 ? 0 : 1;
                return (int)Math.Round(At(row, sensor) + (At(row + 1, sensor) - At(row, sensor)) * (kg - 17 * row) / 17);
            }
            var state = new CustomInputState();
            state.Axis[0] = 32768 + Count(2, topLeft);
            state.Axis[1] = 32768 + Count(3, bottomLeft);
            state.Axis[3] = 32768 + Count(0, topRight);
            state.Axis[4] = 32768 + Count(1, bottomRight);
            return state;
        }

        private static float Read(CustomInputState state, string source)
            => SourceCoercion.EvaluateForBipolarAxisTarget(state, new MappingSource { Descriptor = source }, 0, evaluatedDeviceGuid: "board");

        [Theory]
        [MemberData(nameof(Boards))]
        public void TheLeansFollowTheWeight(string board)
        {
            Calibrate(board);
            void Leans(float x, float y, float topLeft, float topRight, float bottomLeft, float bottomRight)
            {
                var state = Standing(board, topLeft, topRight, bottomLeft, bottomRight);
                Assert.InRange(Read(state, "Balance Lean X"), x - 0.01f, x + 0.01f);
                Assert.InRange(Read(state, "Balance Lean Y"), y - 0.01f, y + 0.01f);
            }

            // 68 kg in the middle, all on one side, and three quarters on it.
            Leans(0, 0, 17, 17, 17, 17);
            Leans(1, 0, 0, 34, 0, 34);
            Leans(-1, 0, 34, 0, 34, 0);
            Leans(0, 1, 34, 34, 0, 0);
            Leans(0, -1, 0, 0, 34, 34);
            Leans(0.5f, 0, 8.5f, 25.5f, 8.5f, 25.5f);
        }

        /// <summary>A board with nobody on it is at rest, also when its
        /// sensors have drifted by a kilogram or two.</summary>
        [Theory]
        [MemberData(nameof(Boards))]
        public void WithNobodyOnIt_TheBoardDoesNotLean(string board)
        {
            Calibrate(board);
            foreach (var state in new[] { Standing(board, 0, 0, 0, 0), Standing(board, 1, 0, 0, 0), Standing(board, 0, 1, 2, 0) })
            {
                Assert.Equal(0f, Read(state, "Balance Lean X"));
                Assert.Equal(0f, Read(state, "Balance Lean Y"));
            }
        }

        [Theory]
        [MemberData(nameof(Boards))]
        public void TheWeightIsWhatItWas(string board)
        {
            Calibrate(board);
            var weight = new MappingSource { Descriptor = "Balance Total Weight" };
            Assert.Equal(68f / 150, SourceCoercion.EvaluateForTriggerTarget(Standing(board, 17, 17, 17, 17), weight, 0, "board"), 3);
            Assert.Equal(0f, SourceCoercion.EvaluateForTriggerTarget(Standing(board, 0, 0, 0, 0), weight, 0, "board"), 3);
        }

        /// <summary>A board whose calibration is not known, such as one shared
        /// from a PC with an earlier version, keeps the ratio of its
        /// counts.</summary>
        [Fact]
        public void WithoutACalibration_TheLeanIsTheRatioOfTheCounts()
        {
            SourceCoercion.BalanceCalibrationProvider = _ => null;
            var state = new CustomInputState();
            for (int i = 0; i < 6; i++) state.Axis[i] = 32768;
            Assert.Equal(0f, Read(state, "Balance Lean X"));
            state.Axis[0] = 32768 + 1000;
            state.Axis[3] = 32768 + 3000;
            Assert.Equal(0.5f, Read(state, "Balance Lean X"), 3);
        }
    }
}

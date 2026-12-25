using System.Linq;
using PadForge.Engine.Common.Mapping;

namespace PadForge.Tests
{
    /// <summary>
    /// A formula comes in with a profile that somebody sent, and the parser
    /// and the tree it makes work by recursion. A stack that is used up ends
    /// PadForge, so brackets inside each other and parts over each other have
    /// a bound, far beyond a formula that somebody types or an import writes.
    /// No formula here is deep enough to use a stack up with the bounds taken
    /// out.
    /// </summary>
    public class MappingExpressionBoundTests
    {
        private static string Many(string text, int times) => string.Concat(Enumerable.Repeat(text, times));

        /// <summary>A formula of so many parts over each other, in each way
        /// that takes no brackets. Only a has an input, so b is 0.</summary>
        private static string Chain(int parts) => "a" + Many("+a", parts - 1);
        private static string Signs(int parts) => Many("-", parts - 1) + "a";
        private static string Questions(int parts) => Many("b?2:", parts - 1) + "a";
        private static string Answers(int parts) => Many("a?", parts - 1) + "a" + Many(":2", parts - 1);

        [Fact]
        public void AFormulaAtTheBounds_IsReadAndComputed()
        {
            const int brackets = MappingExpression.MostNested, parts = MappingExpression.MostDeep;
            float Computed(string formula)
            {
                var compiled = MappingExpression.Compile(formula);
                Assert.True(compiled.IsValid, compiled.Error);
                return compiled.Evaluate(new[] { 1f });
            }

            Assert.Equal(1f, Computed(Many("(", brackets) + "a" + Many(")", brackets)));
            Assert.Equal(1f, Computed(Many("abs(", brackets) + "-a" + Many(")", brackets)));
            Assert.Equal(1000f, Computed(Chain(parts)));
            Assert.Equal(-1f, Computed(Signs(parts)));
            Assert.Equal(1f, Computed(Questions(parts)));
            Assert.Equal(1f, Computed(Answers(parts)));
        }

        [Fact]
        public void OnePastEitherBound_IsAFaultyFormula()
        {
            int brackets = MappingExpression.MostNested + 1, parts = MappingExpression.MostDeep + 1;
            string[] formulas =
            {
                Many("(", brackets) + "a" + Many(")", brackets),
                Many("abs(", brackets) + "a" + Many(")", brackets),
                Many("s[", brackets) + "0" + Many("]", brackets),
                Chain(parts),
                Chain(parts).Replace('+', '*'),
                Chain(parts).Replace("+", "||"),
                Signs(parts),
                Many("+", parts) + "a",
                Questions(parts),
                Answers(parts),
                // Each half is within the bound, and one lies over the other.
                "(" + Chain(parts / 2 + 1) + ")" + Many("+a", parts / 2),
            };
            foreach (string formula in formulas)
            {
                var compiled = MappingExpression.Compile(formula);
                Assert.False(compiled.IsValid);
                Assert.NotEmpty(compiled.Error);
                Assert.Equal(0f, compiled.Evaluate(new[] { 1f }));
            }
        }

        /// <summary>The import of a Steam config lets the strongest of an
        /// axis's gated inputs through with a formula that names every input
        /// once for each of them. It is long, and it is read.</summary>
        [Fact]
        public void TheFormulaOfAnImportWithADozenGatedInputs_IsReadAndComputed()
        {
            string[] inputs = Enumerable.Range(0, 12).Select(i => $"(s[{2 * i}] * (s[{2 * i + 1}] != 0))").ToArray();
            string peak = "max(" + string.Join(", ", inputs.Select(input => $"abs({input})")) + ")";
            string formula = inputs[^1];
            for (int i = inputs.Length - 2; i >= 0; i--)
                formula = $"(abs({inputs[i]}) >= {peak} ? {inputs[i]} : {formula})";

            var compiled = MappingExpression.Compile(formula);
            Assert.True(compiled.IsValid, compiled.Error);
            float[] values = Enumerable.Range(0, 24).Select(i => i % 2 == 0 ? -i / 32f : 1f).ToArray();
            Assert.Equal(-22 / 32f, compiled.Evaluate(values));
            values[23] = 0f;
            Assert.Equal(-20 / 32f, compiled.Evaluate(values));
        }
    }
}

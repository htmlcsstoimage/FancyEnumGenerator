using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;

namespace System.Runtime.CompilerServices
{
    /// <summary>What the compiler looks for on a handler, which netstandard2.0 lacks. (Polyfill's comes with a <c>DefaultInterpolatedStringHandler</c> that every other interpolated string here would then use.)</summary>
    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct)]
    internal sealed class InterpolatedStringHandlerAttribute : Attribute;
}

namespace FancyEnumGenerator.Internal
{
    /// <summary>
    /// Formats an interpolated string as C# source: numbers the same way in every culture, and bools as <c>true</c> and
    /// <c>false</c>. Used through the generator's <c>Code($"...")</c>.
    /// </summary>
    [InterpolatedStringHandler]
    internal readonly ref struct CodeStringHandler
    {
        private readonly StringBuilder _builder;

        public CodeStringHandler(int literalLength, int formattedCount)
        {
            _builder = new StringBuilder(literalLength + formattedCount * 16);
        }

        public void AppendLiteral(string value) => _builder.Append(value);

        public void AppendFormatted(string? value) => _builder.Append(value);

        public void AppendFormatted(char value) => _builder.Append(value);

        public void AppendFormatted(bool value) => _builder.Append(value ? "true" : "false");

        public void AppendFormatted<T>(T value, string? format = null) where T : IFormattable =>
            _builder.Append(value.ToString(format, CultureInfo.InvariantCulture));

        public override string ToString() => _builder.ToString();
    }
}

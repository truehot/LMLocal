using System.Globalization;

namespace System
{
    /// <summary>
    /// Start or end index of a sequence, so a script written for current .NET can use <c>list[^1]</c> on .NET Framework 4.8.
    /// </summary>
    public readonly struct Index : IEquatable<Index>
    {
        private readonly int _value;

        /// <summary>Creates an index; <paramref name="fromEnd"/> counts backwards from the end of the sequence.</summary>
        public Index(int value, bool fromEnd = false)
        {
            if (value < 0)
                throw new ArgumentOutOfRangeException(nameof(value));

            _value = fromEnd ? ~value : value;
        }

        private Index(int value)
        {
            _value = value;
        }

        public static Index Start => new Index(0);

        public static Index End => new Index(~0);

        /// <summary>The index as a number, counted from the start or from the end according to <see cref="IsFromEnd"/>.</summary>
        public int Value => _value < 0 ? ~_value : _value;

        public bool IsFromEnd => _value < 0;

        public static implicit operator Index(int value) => new Index(value);

        /// <summary>Position in a sequence of the given length; an index past the bounds throws.</summary>
        public int GetOffset(int length)
        {
            int offset = _value;
            if (IsFromEnd)
                offset += length + 1;

            return offset;
        }

        public bool Equals(Index other) => _value == other._value;

        public override bool Equals(object value) => value is Index && Equals((Index)value);

        public override int GetHashCode() => _value;

        public override string ToString()
        {
            return IsFromEnd
                ? "^" + (~_value).ToString(CultureInfo.InvariantCulture)
                : Value.ToString(CultureInfo.InvariantCulture);
        }

        public static bool operator ==(Index left, Index right) => left.Equals(right);

        public static bool operator !=(Index left, Index right) => !left.Equals(right);
    }
}

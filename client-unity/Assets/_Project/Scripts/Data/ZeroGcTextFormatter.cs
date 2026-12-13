using System;

namespace Velo.Core.Data
{
    /// <summary>
    /// Zero-GC text formatter writing directly into a pre-allocated char[] buffer
    /// for use with TMP_Text.SetCharArray without any managed string allocation.
    /// </summary>
    public sealed class ZeroGcTextFormatter
    {
        private readonly char[] _buffer;
        private int _length;

        public char[] Buffer => _buffer;
        public int Length => _length;

        public ZeroGcTextFormatter(int capacity = 128)
        {
            if (capacity <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(capacity));
            }

            _buffer = new char[capacity];
            _length = 0;
        }

        public ZeroGcTextFormatter Clear()
        {
            _length = 0;
            return this;
        }

        public ZeroGcTextFormatter AppendChar(char c)
        {
            if (_length < _buffer.Length)
            {
                _buffer[_length++] = c;
            }
            return this;
        }

        public ZeroGcTextFormatter AppendLiteral(string literal)
        {
            if (literal == null)
            {
                return this;
            }

            int count = literal.Length;
            int remaining = _buffer.Length - _length;
            if (count > remaining)
            {
                count = remaining;
            }

            for (int i = 0; i < count; i++)
            {
                _buffer[_length++] = literal[i];
            }

            return this;
        }

        public ZeroGcTextFormatter AppendInt(int value)
        {
            if (value == 0)
            {
                return AppendChar('0');
            }

            long v = value;
            if (v < 0)
            {
                AppendChar('-');
                v = -v;
            }

            int start = _length;
            while (v > 0 && _length < _buffer.Length)
            {
                _buffer[_length++] = (char)('0' + (v % 10));
                v /= 10;
            }

            ReverseRange(start, _length - 1);
            return this;
        }

        public ZeroGcTextFormatter AppendIntPadded2(int value)
        {
            if (value < 0)
            {
                AppendChar('-');
                value = -value;
            }

            if (value < 10)
            {
                AppendChar('0');
            }

            return AppendInt(value);
        }

        public ZeroGcTextFormatter AppendFixed(float value, int decimals)
        {
            if (float.IsNaN(value) || float.IsInfinity(value))
            {
                return AppendLiteral("--");
            }

            if (decimals <= 0)
            {
                return AppendInt((int)Math.Round(value));
            }

            if (decimals > 4)
            {
                decimals = 4;
            }

            double d = value;
            if (d < 0.0)
            {
                AppendChar('-');
                d = -d;
            }

            int scale = 1;
            for (int i = 0; i < decimals; i++)
            {
                scale *= 10;
            }

            long scaled = (long)Math.Round(d * scale);
            long integerPart = scaled / scale;
            long fractionalPart = scaled % scale;

            AppendLong(integerPart);
            AppendChar('.');

            int divisor = scale / 10;
            for (int i = 0; i < decimals; i++)
            {
                long digit = (fractionalPart / divisor) % 10;
                AppendChar((char)('0' + digit));
                divisor /= 10;
            }

            return this;
        }

        public ZeroGcTextFormatter AppendTimerMmSs(int totalSeconds)
        {
            if (totalSeconds < 0)
            {
                AppendChar('-');
                totalSeconds = -totalSeconds;
            }

            int minutes = totalSeconds / 60;
            int seconds = totalSeconds % 60;
            AppendIntPadded2(minutes);
            AppendChar(':');
            AppendIntPadded2(seconds);
            return this;
        }

        public bool SequenceEquals(string expected)
        {
            if (expected == null || expected.Length != _length)
            {
                return false;
            }

            for (int i = 0; i < _length; i++)
            {
                if (_buffer[i] != expected[i])
                {
                    return false;
                }
            }

            return true;
        }

        private void AppendLong(long value)
        {
            if (value == 0)
            {
                AppendChar('0');
                return;
            }

            int start = _length;
            while (value > 0 && _length < _buffer.Length)
            {
                _buffer[_length++] = (char)('0' + (value % 10));
                value /= 10;
            }

            ReverseRange(start, _length - 1);
        }

        private void ReverseRange(int left, int right)
        {
            while (left < right)
            {
                char tmp = _buffer[left];
                _buffer[left] = _buffer[right];
                _buffer[right] = tmp;
                left++;
                right--;
            }
        }
    }
}

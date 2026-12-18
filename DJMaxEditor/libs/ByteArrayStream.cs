using System;
using System.IO;
using System.Text;

namespace DJMaxEditor
{
    class ByteArrayStream : Stream
    {
        public int Available
        {
            get
            {
                int remaining = _length - _pos;
                return remaining > 0 ? remaining : 0;
            }
        }

        public override long Position
        {
            get => _pos;
            set
            {
                if (value < 0 || value > int.MaxValue)
                {
                    throw new ArgumentOutOfRangeException(nameof(value));
                }
                _pos = (int)value;
            }
        }

        public override long Length => _length;

        public override bool CanRead => true;

        public override bool CanWrite => true;

        public override bool CanSeek => true;

        public ByteArrayStream()
        {
            _array = new byte[256];
            _length = 0;
            _pos = 0;
        }

        public ByteArrayStream(byte[] array)
        {
            _array = array ?? Array.Empty<byte>();
            _length = _array.Length;
            _pos = 0;
        }

        public byte[] GetData()
        {
            byte[] copy = new byte[_length];
            Buffer.BlockCopy(_array, 0, copy, 0, _length);
            return copy;
        }

        public void Skip(uint bytes)
        {
            long next = (long)_pos + bytes;
            if (next > _length)
            {
                throw new EndOfStreamException();
            }
            _pos = (int)next;
        }

        public string ReadString(int l)
        {
            if (l < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(l));
            }
            if (l == 0)
            {
                return string.Empty;
            }

            EnsureReadable(l);
            int end = _pos;
            int limit = _pos + l;
            while (end < limit && _array[end] != 0)
            {
                end++;
            }

            string result = Encoding.ASCII.GetString(_array, _pos, end - _pos).Trim();
            _pos = limit;
            return result;
        }

        public void Seek(uint pos)
        {
            if (pos > int.MaxValue)
            {
                throw new ArgumentOutOfRangeException(nameof(pos));
            }
            _pos = (int)pos;
        }

        public void Seek(int pos)
        {
            if (pos < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(pos));
            }
            _pos = pos;
        }

        public ushort ReadUShort()
        {
            EnsureReadable(2);
            int p = _pos;
            _pos += 2;
            return (ushort)(_array[p] | (_array[p + 1] << 8));
        }

        public new byte ReadByte()
        {
            EnsureReadable(1);
            return _array[_pos++];
        }

        public byte[] ReadBytes(int l)
        {
            if (l < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(l));
            }
            EnsureReadable(l);
            byte[] arr = new byte[l];
            Buffer.BlockCopy(_array, _pos, arr, 0, l);
            _pos += l;
            return arr;
        }

        public float ReadFloat()
        {
            EnsureReadable(4);
            float value = BitConverter.ToSingle(_array, _pos);
            _pos += 4;
            return value;
        }

        public uint ReadUInt()
        {
            EnsureReadable(4);
            int p = _pos;
            _pos += 4;
            return (uint)(_array[p]
                | (_array[p + 1] << 8)
                | (_array[p + 2] << 16)
                | (_array[p + 3] << 24));
        }

        public int ReadInt()
        {
            return unchecked((int)ReadUInt());
        }

        public void Read(byte[] dest)
        {
            if (dest == null)
            {
                throw new ArgumentNullException(nameof(dest));
            }
            EnsureReadable(dest.Length);
            Buffer.BlockCopy(_array, _pos, dest, 0, dest.Length);
            _pos += dest.Length;
        }

        public bool LengthAvailable(int len)
        {
            return len >= 0 && Available >= len;
        }

        public void WriteString(string str, int length)
        {
            if (length < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(length));
            }
            if (length == 0)
            {
                return;
            }

            byte[] buffer = new byte[length];
            if (!string.IsNullOrEmpty(str))
            {
                byte[] encoded = Encoding.ASCII.GetBytes(str);
                int count = Math.Min(encoded.Length, length);
                Buffer.BlockCopy(encoded, 0, buffer, 0, count);
            }
            Write(buffer, 0, length);
        }

        public void Write(byte[] data)
        {
            if (data == null)
            {
                throw new ArgumentNullException(nameof(data));
            }
            Write(data, 0, data.Length);
        }

        private void ZeroGapBeforeWrite()
        {
            if (_pos > _length)
            {
                EnsureCapacity(_pos);
                Array.Clear(_array, _length, _pos - _length);
            }
        }

        private void EnsureWriteRange(int byteCount)
        {
            long required = (long)_pos + byteCount;
            if (required > int.MaxValue)
            {
                throw new IOException("Stream length exceeded maximum capacity.");
            }
            EnsureCapacity((int)required);
            if (_pos > _length)
            {
                Array.Clear(_array, _length, _pos - _length);
            }
        }

        public override void WriteByte(byte b)
        {
            EnsureWriteRange(1);
            _array[_pos++] = b;
            if (_pos > _length)
            {
                _length = _pos;
            }
        }

        public void WriteFloat(float f)
        {
            byte[] res = BitConverter.GetBytes(f);
            Write(res, 0, 4);
        }

        public void WriteUShort(ushort u)
        {
            EnsureWriteRange(2);
            _array[_pos++] = (byte)u;
            _array[_pos++] = (byte)(u >> 8);
            if (_pos > _length)
            {
                _length = _pos;
            }
        }

        public void writeUInt(uint u)
        {
            EnsureWriteRange(4);
            _array[_pos++] = (byte)u;
            _array[_pos++] = (byte)(u >> 8);
            _array[_pos++] = (byte)(u >> 16);
            _array[_pos++] = (byte)(u >> 24);
            if (_pos > _length)
            {
                _length = _pos;
            }
        }

        public void writeInt(int i)
        {
            writeUInt(unchecked((uint)i));
        }

        public void writeLong(long u)
        {
            EnsureWriteRange(8);
            _array[_pos++] = (byte)u;
            _array[_pos++] = (byte)(u >> 8);
            _array[_pos++] = (byte)(u >> 16);
            _array[_pos++] = (byte)(u >> 24);
            _array[_pos++] = (byte)(u >> 32);
            _array[_pos++] = (byte)(u >> 40);
            _array[_pos++] = (byte)(u >> 48);
            _array[_pos++] = (byte)(u >> 56);
            if (_pos > _length)
            {
                _length = _pos;
            }
        }

        #region stream overrrided functions

        public override long Seek(long offset, SeekOrigin origin)
        {
            long target;
            switch (origin)
            {
                case SeekOrigin.Begin:
                    target = offset;
                    break;
                case SeekOrigin.Current:
                    target = _pos + offset;
                    break;
                case SeekOrigin.End:
                    target = _length + offset;
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(origin));
            }

            if (target < 0 || target > int.MaxValue)
            {
                throw new IOException("Attempted to seek before the beginning or past the maximum size of the stream.");
            }

            _pos = (int)target;
            return _pos;
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (buffer == null)
            {
                throw new ArgumentNullException(nameof(buffer));
            }
            if (offset < 0 || count < 0 || offset > buffer.Length || count > buffer.Length - offset)
            {
                throw new ArgumentOutOfRangeException(nameof(count));
            }

            int available = Available;
            int toCopy = Math.Min(count, available);
            if (toCopy <= 0)
            {
                return 0;
            }

            Buffer.BlockCopy(_array, _pos, buffer, offset, toCopy);
            _pos += toCopy;
            return toCopy;
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            if (buffer == null)
            {
                throw new ArgumentNullException(nameof(buffer));
            }
            if (offset < 0 || count < 0 || offset > buffer.Length || count > buffer.Length - offset)
            {
                throw new ArgumentOutOfRangeException(nameof(count));
            }
            if (count == 0)
            {
                return;
            }

            EnsureWriteRange(count);
            Buffer.BlockCopy(buffer, offset, _array, _pos, count);
            _pos += count;
            if (_pos > _length)
            {
                _length = _pos;
            }
        }

        public override void SetLength(long value)
        {
            if (value < 0 || value > int.MaxValue)
            {
                throw new ArgumentOutOfRangeException(nameof(value));
            }
            int newLength = (int)value;
            EnsureCapacity(newLength);
            if (newLength > _length)
            {
                Array.Clear(_array, _length, newLength - _length);
            }
            else if (newLength < _length)
            {
                Array.Clear(_array, newLength, _length - newLength);
            }
            _length = newLength;
            if (_pos > _length)
            {
                _pos = _length;
            }
        }

        public override void Flush()
        {
        }

        #endregion // stream overrrided functions

        private void EnsureReadable(int count)
        {
            if (count < 0 || count > Available)
            {
                throw new EndOfStreamException();
            }
        }

        private void EnsureCapacity(int required)
        {
            if (required <= _array.Length)
            {
                return;
            }

            long newCapacity = Math.Max(256L, (long)_array.Length * 2L);
            if (newCapacity < required)
            {
                newCapacity = required;
            }
            if (newCapacity > int.MaxValue)
            {
                newCapacity = int.MaxValue;
            }
            Array.Resize(ref _array, (int)newCapacity);
        }

        private byte[] _array;
        private int _length;
        private int _pos;
    }
}

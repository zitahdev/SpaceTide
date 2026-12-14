using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Spacetide.Core;

namespace Spacetide.UI
{
    public static partial class Export
    {
        sealed class CsvRowWriter
        {
            // Categories are fixed labels. Some contain commas, so quote them once for all rows.
            static readonly string[] CsvTypes = Array.ConvertAll((FileCategory[])Enum.GetValues(typeof(FileCategory)),
                category => Quote(FileTypes.Name(category)));
            readonly TextWriter _writer;
            readonly char[] _digits = new char[20];
            readonly char[] _date = "0000-00-00 00:00:00".ToCharArray();
            int _parent = -1, _firstNameLength;
            string _firstPath, _prefix;
            bool _plainPrefix;
            char[] _letters = new char[256];   // a name's letters, written straight from here

            internal CsvRowWriter(TextWriter writer) { _writer = writer; }

            void Number(long value)
            {
                int start = _digits.Length;
                ulong magnitude = value < 0 ? (ulong)(-(value + 1)) + 1 : (ulong)value;
                do
                {
                    ulong next = magnitude / 10;
                    _digits[--start] = (char)('0' + (magnitude - next * 10));
                    magnitude = next;
                } while (magnitude != 0);
                if (value < 0) _digits[--start] = '-';
                _writer.Write(_digits, start, _digits.Length - start);
            }

            void Pair(int start, int value)
            {
                _date[start] = (char)('0' + value / 10);
                _date[start + 1] = (char)('0' + value % 10);
            }

            void Date(long fileTime)
            {
                var d = Format.FromFileTime(fileTime);
                if (d == DateTime.MinValue) return;
                int year = d.Year;
                Pair(0, year / 100);
                Pair(2, year % 100);
                Pair(5, d.Month);
                Pair(8, d.Day);
                Pair(11, d.Hour);
                Pair(14, d.Minute);
                Pair(17, d.Second);
                _writer.Write(_date, 0, _date.Length);
            }

            void WritePath(FileTree tree, int node)
            {
                int parent = tree.Parent[node], length = tree.NameLen[node];
                if (node == tree.Root || parent < 0 || parent != _parent || _firstPath == null)
                {
                    string full = tree.GetPath(node);
                    _firstPath = node == tree.Root || parent < 0 ? null : full;
                    _firstNameLength = length;
                    _prefix = null;
                    _parent = parent;
                    _writer.Write(Quote(full));
                    return;
                }

                // Successive siblings share the exact prefix (including multi-volume roots).
                if (_prefix == null)
                {
                    _prefix = _firstPath.Substring(0, _firstPath.Length - _firstNameLength);
                    _plainPrefix = _prefix.Length > 0 && _prefix[0] != ' ' &&
                        "=+-@".IndexOf(_prefix[0]) < 0 && _prefix.IndexOfAny(QuotedCharacters) < 0;
                }
                if (_plainPrefix && length > 0)
                {
                    if (_letters.Length < length) _letters = new char[length];
                    var names = _letters;
                    Letters.CopyTo(tree.Names, tree.WideNames, tree.NameStart[node], length, names, 0);
                    int i = names[length - 1] == ' ' ? 0 : length;
                    for (int k = 0; k < i; k++)
                    {
                        char c = names[k];
                        if (c == ',' || c == '"' || c == '\n' || c == '\r') i = 0;
                    }
                    if (i == length)
                    {
                        _writer.Write(_prefix);
                        _writer.Write(names, 0, length);
                        return;
                    }
                }
                _writer.Write(Quote(_prefix + tree.GetName(node)));
            }

            internal void Row(FileTree tree, int node, bool report, bool includeType)
            {
                WritePath(tree, node);
                _writer.Write(',');
                Number(tree.Size[node]);
                _writer.Write(',');
                Number(tree.Alloc[node]);
                _writer.Write(',');
                if (report)
                {
                    Number(tree.IsDir(node) ? tree.Files[node] : 1);
                    _writer.Write(',');
                    Number(tree.Dirs[node]);
                    _writer.Write(',');
                }
                else
                {
                    _writer.Write(CsvTypes[(int)FileTypes.Of(tree, node)]);
                    _writer.Write(',');
                }
                Date(tree.Modified[node]);
                if (report)
                {
                    _writer.Write(',');
                    Number(tree.Recent[node]);
                    if (includeType)
                    {
                        _writer.Write(',');
                        _writer.Write(CsvTypes[(int)FileTypes.Of(tree, node)]);
                    }
                }
                _writer.WriteLine();
            }
        }

        // Format independent stretches of a large CSV concurrently, then append in traversal order.
        // Long paths can fill a block before it has reached its row limit.
        sealed class CsvBatch
        {
            const int RowsPerWorker = 512;
            readonly FileTree _tree;
            readonly StreamWriter _output;
            readonly bool _report, _includeType;
            readonly CsvRowWriter _single;
            readonly int[] _nodes;
            readonly Chunk[] _chunks;
            int _count;

            sealed class Chunk
            {
                public readonly MemoryStream Bytes = new MemoryStream();
                public readonly StreamWriter Encoder;
                public readonly CsvRowWriter Writer;
                public int Next;

                public Chunk()
                {
                    Encoder = new StreamWriter(Bytes, new UTF8Encoding(false), 4096, true);
                    Writer = new CsvRowWriter(Encoder);
                }
            }
            internal CsvBatch(FileTree tree, StreamWriter output, bool report, bool includeType, long expected)
            {
                _tree = tree;
                _output = output;
                _report = report;
                _includeType = includeType;
                _single = new CsvRowWriter(output);
                if (expected < 8192 || Environment.ProcessorCount < 2) return;
                int workers = (int)Math.Min(Math.Min(32, Environment.ProcessorCount), (expected + RowsPerWorker - 1) / RowsPerWorker);
                _nodes = new int[workers * RowsPerWorker];
                _chunks = new Chunk[workers];
                output.Flush(); // emit the header and the one UTF-8 BOM before appending encoded blocks
                for (int i = 0; i < workers; i++) _chunks[i] = new Chunk();
            }

            internal void Add(int node)
            {
                if (_nodes == null)
                {
                    _single.Row(_tree, node, _report, _includeType);
                    return;
                }
                _nodes[_count++] = node;
                if (_count == _nodes.Length) Flush();
            }

            internal void Flush()
            {
                if (_count == 0) return;
                int chunks = Math.Min(_chunks.Length, (_count + 127) / 128);
                int width = (_count + chunks - 1) / chunks;
                Parallel.For(0, chunks, i =>
                {
                    var chunk = _chunks[i];
                    chunk.Bytes.SetLength(0);
                    int end = Math.Min(_count, (i + 1) * width);
                    int next = i * width;
                    while (next < end && chunk.Bytes.Length < 192 * 1024)
                    {
                        int n = _nodes[next++];
                        chunk.Writer.Row(_tree, n, _report, _includeType);
                    }
                    chunk.Next = next;
                    chunk.Encoder.Flush();
                });
                for (int i = 0; i < chunks; i++)
                {
                    var chunk = _chunks[i];
                    chunk.Bytes.WriteTo(_output.BaseStream);
                    int end = Math.Min(_count, (i + 1) * width);
                    if (chunk.Next == end) continue;
                    // Very long paths can fill a worker's buffer. Stream the rest of its rows
                    // before the next worker's bytes so export memory is independent of tree depth.
                    for (int j = chunk.Next; j < end; j++)
                    {
                        int n = _nodes[j];
                        _single.Row(_tree, n, _report, _includeType);
                    }
                    _output.Flush();
                }
                _count = 0;
            }
        }
    }
}

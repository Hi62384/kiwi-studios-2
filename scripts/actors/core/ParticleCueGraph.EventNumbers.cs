using Godot;
using System;
using System.Collections.Generic;
using Settings = Godot.Collections.Dictionary;

internal sealed partial class ParticleCueGraph
{
    // A compiled, topologically ordered scalar program. Each instruction is four
    // doubles: opcode, operand/register (or seed low), operand (or seed high),
    // literal. It is deliberately independent of Godot objects during evaluation.
    internal sealed class EventNumberProgram
    {
        private const int Stride = 4;
        // Reserved non-metric opcodes. Three samples per data row; the
        // evaluation instruction references the input and first data row.
        private const int CurveData = 16, CurveLookup = 17, PayloadRead = 18, SelectValue = 19, MaterialRead = 20;
        private const int OriginalMetrics = 16, FirstMaterialMetric = 21, FirstTransformMetric = 23;
        private const int ReferenceData = 24, ReferenceMatch = 25;
        private const int ReferenceCharactersPerOperand = 3, ReferenceCharactersPerRow = 9;
        private const double MaximumReferenceWord = (1UL << 48) - 1;
        private const int CurveSamples = 65;
        private static bool IsData(double opcode) => opcode is CurveData or ReferenceData;
        private static bool HasFirstRegisterOperand(int op) => HasRegisterOperands(op) || op == ReferenceMatch;
        private static bool HasRegisterOperands(int op) => op >= 32 || op is CurveLookup or SelectValue;
        internal const int MaximumInstructions = MaximumNodes * 3;
        internal const int MaximumConditionInstructions = MaximumNodes * 4;
        private readonly double[] _code;
        internal int Count => _code.Length / Stride;
        internal double[] ToData() => (double[])_code.Clone();
        private EventNumberProgram(double[] code) => _code = code;

        internal static EventNumberProgram? Read(double[] code)
        {
            if (code.Length == 0 || code.Length % Stride != 0 || code.Length / Stride > MaximumInstructions) return null;
            for (int index = 0; index < code.Length; index += Stride)
            {
                double op = code[index], a = code[index + 1], b = code[index + 2], value = code[index + 3];
                if (!double.IsFinite(op) || !double.IsFinite(a) || !double.IsFinite(b) || !double.IsFinite(value) ||
                    op != Math.Truncate(op)) return null;
                if (op == ReferenceData)
                {
                    if (!ReferenceWord(a) || !ReferenceWord(b) || !ReferenceWord(value)) return null;
                    continue;
                }
                if (op == CurveData)
                {
                    if (a is < 0 or > 1 || b is < 0 or > 1 || value is < 0 or > 1) return null;
                    continue;
                }
                if (a != Math.Truncate(a) || b != Math.Truncate(b)) return null;
                if (op == ReferenceMatch)
                {
                    int rows = ((int)Math.Clamp(b, 0, MaximumEventReferenceLength) + ReferenceCharactersPerRow - 1) /
                        ReferenceCharactersPerRow;
                    if (a < 0 || b < 1 || b > MaximumEventReferenceLength || a + rows > index / Stride || value is not (0 or 1))
                        return null;
                    for (int row = 0; row < rows; row++)
                        if (code[((int)a + row) * Stride] != ReferenceData) return null;
                }
                else if (op == CurveLookup)
                {
                    int count = index / Stride, rows = (CurveSamples + 2) / 3;
                    if (value != CurveSamples || a < 0 || a >= count || b < 0 || b + rows > count ||
                        IsData(code[(int)a * Stride])) return null;
                    for (int k = 0; k < rows; k++)
                        if (code[((int)b + k) * Stride] != CurveData) return null;
                }
                else if (op == SelectValue)
                {
                    int count = index / Stride;
                    if (value != Math.Truncate(value) || a < 0 || a >= count ||
                        b < 0 || b >= count || value < 0 || value >= count ||
                        IsData(code[(int)a * Stride]) || IsData(code[(int)b * Stride]) ||
                        IsData(code[(int)value * Stride])) return null;
                }
                else if (op is PayloadRead or MaterialRead)
                {
                    if (a != 0 || b != 0 || value != Math.Truncate(value) || value < 0 ||
                        value > (op == PayloadRead ? TransformFields.LastField : 1)) return null;
                }
                else if (op >= 32 && op < 32 + EventMathOperations.Length)
                {
                    int count = index / Stride;
                    if (a < 0 || a >= count || b < 0 || b >= count ||
                        IsData(code[(int)a * Stride]) || IsData(code[(int)b * Stride])) return null;
                }
                else if (op == 5)
                {
                    if (a < 0 || a > uint.MaxValue || b < 0 || b > uint.MaxValue) return null;
                }
                else if (op < 0 || op >= OriginalMetrics || a != 0 || b != 0) return null;
            }
            return IsData(code[^Stride]) ? null : new EventNumberProgram((double[])code.Clone());
        }

        private static bool ReferenceWord(double value) =>
            value >= 0 && value <= MaximumReferenceWord && value == Math.Truncate(value);

        internal static EventNumberProgram CompareReference(string reference, bool resource)
        {
            if (string.IsNullOrEmpty(reference) || reference == ParticleLinkedSubgraph.MissingSource ||
                reference.Length > MaximumEventReferenceLength) return Missing;
            int rows = (reference.Length + ReferenceCharactersPerRow - 1) / ReferenceCharactersPerRow;
            var code = new double[(rows + 1) * Stride];
            for (int row = 0; row < rows; row++) code[row * Stride] = ReferenceData;
            for (int i = 0; i < reference.Length; i++)
            {
                int operand = i / ReferenceCharactersPerOperand;
                int slot = operand / 3 * Stride + 1 + operand % 3;
                code[slot] += (ulong)reference[i] << (16 * (i % ReferenceCharactersPerOperand));
            }
            code[^Stride] = ReferenceMatch;
            code[^2] = reference.Length;
            code[^1] = resource ? 1 : 0;
            return new EventNumberProgram(code);
        }

        private double MatchReference(int row, int length, string? actual)
        {
            if (string.IsNullOrEmpty(actual)) return double.NaN;
            if (actual.Length != length) return 0;
            for (int i = 0; i < length; i++)
            {
                int operand = i / ReferenceCharactersPerOperand;
                int slot = (row + operand / 3) * Stride + 1 + operand % 3;
                char expected = (char)((ulong)_code[slot] >> (16 * (i % ReferenceCharactersPerOperand)));
                if (expected != actual[i]) return 0;
            }
            return 1;
        }

        internal static readonly EventNumberProgram Missing = new([0, 0, 0, 0, 35, 0, 0, 0]);

        internal static EventNumberProgram Constant(double value) =>
            new([0, 0, 0, double.IsFinite(value) ? value : 0]);

        internal double Evaluate(double occurrence, int repetition, SceneCue? scene)
        {
            Span<double> registers = stackalloc double[Count];
            for (int index = 0; index < Count; index++)
            {
                int at = index * Stride, op = (int)_code[at];
                double value;
                if (IsData(op)) value = double.NaN;
                else if (op == ReferenceMatch)
                    value = MatchReference((int)_code[at + 1], (int)_code[at + 2],
                        _code[at + 3] == 0 ? scene?.Info?.Actor : scene?.Payload?.ResourceId);
                else if (op == CurveLookup)
                {
                    double input = registers[(int)_code[at + 1]];
                    if (!double.IsFinite(input)) value = double.NaN;
                    else
                    {
                        double x = Math.Clamp(input, 0, 1) * (CurveSamples - 1);
                        int left = Math.Min((int)x, CurveSamples - 2);
                        int first = (int)_code[at + 2];
                        double a = _code[(first + left / 3) * Stride + 1 + left % 3];
                        int right = left + 1;
                        double b = _code[(first + right / 3) * Stride + 1 + right % 3];
                        value = a + (b - a) * (x - left);
                    }
                }
                else if (op == SelectValue)
                {
                    double condition = registers[(int)_code[at + 1]];
                    value = double.IsFinite(condition) ?
                        registers[(int)_code[at + (condition > 0 ? 2 : 3)]] : double.NaN;
                }
                else if (op == PayloadRead)
                    value = scene?.Payload?.Read((int)_code[at + 3]) ?? double.NaN;
                else if (op == MaterialRead)
                    value = scene?.Info?.Material?.Read((int)_code[at + 3]) ?? double.NaN;
                else if (op >= 32)
                    value = EventMath(op - 32, registers[(int)_code[at + 1]], registers[(int)_code[at + 2]]);
                else value = op switch
                {
                    0 => _code[at + 3],
                    1 => scene?.Energy ?? double.NaN,
                    2 => scene?.ImpactSpeed ?? double.NaN,
                    3 => repetition,
                    4 => occurrence,
                    5 => EventRandom(((ulong)(uint)_code[at + 2] << 32 | (uint)_code[at + 1]) ^
                        ContextSeed(scene?.Info), occurrence, repetition),
                    6 => (double?)scene?.Point.X ?? double.NaN,
                    7 => (double?)scene?.Point.Y ?? double.NaN,
                    8 => (double?)scene?.Point.Z ?? double.NaN,
                    9 => (double?)scene?.Normal?.X ?? double.NaN,
                    10 => (double?)scene?.Normal?.Y ?? double.NaN,
                    11 => (double?)scene?.Normal?.Z ?? double.NaN,
                    12 => (double?)scene?.Velocity?.X ?? double.NaN,
                    13 => (double?)scene?.Velocity?.Y ?? double.NaN,
                    14 => (double?)scene?.Velocity?.Z ?? double.NaN,
                    15 => scene?.Time ?? occurrence,
                    _ => double.NaN
                };
                registers[index] = double.IsFinite(value) ? value : double.NaN;
            }
            return registers[Count - 1];
        }

        // Small compile-time assembler for typed calculations. Import each
        // upstream program once per scalar result and preserve relative curve
        // table offsets. No allocations or Godot calls are added at evaluation.
        internal sealed class Expression
        {
            private readonly List<double> _instructions = new();
            private readonly Dictionary<EventNumberProgram, int> _imports = new();
            private int Append(int op, double a = 0, double b = 0, double literal = 0)
            {
                if (_instructions.Count / Stride >= MaximumInstructions) return -1;
                int register = _instructions.Count / Stride;
                _instructions.Add(op); _instructions.Add(a); _instructions.Add(b); _instructions.Add(literal);
                return register;
            }
            internal int Import(EventNumberProgram? program)
            {
                if (program == null) return -1;
                if (_imports.TryGetValue(program, out int register)) return register;
                int start = _instructions.Count / Stride;
                if (start + program.Count > MaximumInstructions) return -1;
                for (int i = 0; i < program._code.Length; i += Stride)
                {
                    int op = (int)program._code[i];
                    double a = program._code[i + 1], b = program._code[i + 2];
                    Append(op, HasFirstRegisterOperand(op) ? a + start : a,
                        HasRegisterOperands(op) ? b + start : b, program._code[i + 3] + (op == SelectValue ? start : 0));
                }
                return _imports[program] = start + program.Count - 1;
            }
            internal int Literal(double value) => double.IsFinite(value) ? Append(0, literal: value) : -1;
            internal int Op(int op, int a, int b) => a < 0 || b < 0 ? -1 : Append(32 + op, a, b);
            internal int Select(int condition, int yes, int no) =>
                condition < 0 || yes < 0 || no < 0 ? -1 : Append(SelectValue, condition, yes, no);
            internal int SampleTable(int input, Func<int, double> sample)
            {
                if (input < 0) return -1;
                int first = _instructions.Count / Stride;
                for (int i = 0; i < CurveSamples; i += 3)
                    if (Append(CurveData, sample(i), sample(Math.Min(i + 1, CurveSamples - 1)),
                        sample(Math.Min(i + 2, CurveSamples - 1))) < 0) return -1;
                return Append(CurveLookup, input, first, CurveSamples);
            }
            internal int Unary(int op, int a) => Op(op, a, a);
            internal int Unit(int value) => Op(4, Op(5, value, Literal(0)), Literal(1));
            internal int Dot(Func<int, int> a, Func<int, int> b) =>
                Op(0, Op(0, Op(2, a(0), b(0)), Op(2, a(1), b(1))), Op(2, a(2), b(2)));
            internal int Cross(Func<int, int> a, Func<int, int> b, int axis)
            {
                int next = (axis + 1) % 3, last = (axis + 2) % 3;
                return Op(1, Op(2, a(next), b(last)), Op(2, a(last), b(next)));
            }
            internal int Length(Func<int, int> a) => Unary(9, Dot(a, a));
            internal int Mix(int a, int b, int factor) => Op(0, a, Op(2, Op(1, b, a), Unit(factor)));
            internal EventNumberProgram? Finish(int output)
            {
                if (output < 0) return null;
                if (output != _instructions.Count / Stride - 1)
                    output = Op(0, output, Literal(0));
                return output >= 0 ? Read(_instructions.ToArray()) : null;
            }
        }

        internal static EventNumberProgram? Choose(EventNumberProgram condition, EventNumberProgram yes, EventNumberProgram no)
        {
            var expression = new Expression();
            return expression.Finish(expression.Select(expression.Import(condition), expression.Import(yes), expression.Import(no)));
        }

        internal static EventNumberProgram? GradientChannel(EventNumberProgram input, Gradient? gradient, int channel)
        {
            var expression = new Expression();
            double scale = channel == 3 ? 1 : 8;
            double Sample(int i)
            {
                float position = (float)i / (CurveSamples - 1);
                var color = gradient?.Sample(position) ?? new Color(position, position, position, 1);
                return Math.Clamp(color[channel] / scale, 0, 1);
            }
            int sample = expression.SampleTable(expression.Import(input), Sample);
            return expression.Finish(expression.Op(2, sample, expression.Literal(scale)));
        }

        // Stable, independent streams for components of the same authored
        // tuple. Channel zero deliberately retains the node's ordinary seed.
        internal static ulong ChannelSalt(int channel) => channel switch
        {
            1 => 0xAEF17502108EF2D9UL, 2 => 0x9E3779B97F4A7C15UL,
            3 => 0xE1B387A45720C92DUL, _ => 0
        };

        // Compile with existing metric and arithmetic opcodes so baked and
        // live schedules use the identical evaluator and validation budget.
        internal static EventNumberProgram? RandomBetween(EventNumberProgram first, EventNumberProgram last,
            ulong seed, int levels)
        {
            var code = new List<double>();
            int Append(int op, double a = 0, double b = 0, double literal = 0)
            {
                if (code.Count / Stride >= MaximumInstructions) return -1;
                int register = code.Count / Stride;
                code.Add(op); code.Add(a); code.Add(b); code.Add(literal);
                return register;
            }
            int Import(EventNumberProgram program)
            {
                int start = code.Count / Stride;
                if (start + program.Count > MaximumInstructions) return -1;
                for (int i = 0; i < program._code.Length; i += Stride)
                {
                    int op = (int)program._code[i];
                    double a = program._code[i + 1], b = program._code[i + 2];
                    Append(op, HasFirstRegisterOperand(op) ? a + start : a,
                        HasRegisterOperands(op) ? b + start : b, program._code[i + 3] + (op == SelectValue ? start : 0));
                }
                return start + program.Count - 1;
            }
            int Op(int op, int a, int b) => a < 0 || b < 0 ? -1 : Append(32 + op, a, b);
            int firstRegister = Import(first), lastRegister = Import(last);
            int fraction = Append(5, (uint)seed, (uint)(seed >> 32));
            levels = Math.Clamp(levels, 0, 256);
            if (levels >= 2)
            {
                int count = Append(0, literal: levels);
                int lastLevel = Append(0, literal: levels - 1);
                int scaled = Op(2, fraction, count);
                int rounded = Op(13, scaled, scaled);
                fraction = Op(3, Op(4, rounded, lastLevel), lastLevel);
            }
            int result = Op(0, firstRegister, Op(2, Op(1, lastRegister, firstRegister), fraction));
            return result >= 0 ? Read(code.ToArray()) : null;
        }

        // Append affine arithmetic to existing scalar bytecode, preserving
        // metric/random identity and the existing instruction budget.
        internal static EventNumberProgram? Affine(EventTupleProgram source, Vector3 coefficients, double translation)
        {
            if (!coefficients.IsFinite() || !double.IsFinite(translation)) return null;
            var code = new List<double>();
            int Append(int op, double a = 0, double b = 0, double literal = 0)
            {
                int index = code.Count / Stride;
                code.Add(op); code.Add(a); code.Add(b); code.Add(literal);
                return index;
            }
            int result = Append(0, literal: translation);
            for (int axis = 0; axis < 3; axis++)
            {
                if (coefficients[axis] == 0) continue;
                if (source.Component(axis) is not { } part || code.Count / Stride + part.Count + 3 > MaximumInstructions)
                    return null;
                int start = code.Count / Stride;
                for (int i = 0; i < part._code.Length; i += Stride)
                {
                    int op = (int)part._code[i];
                    double a = part._code[i + 1], b = part._code[i + 2];
                    Append(op, HasFirstRegisterOperand(op) ? a + start : a, HasRegisterOperands(op) ? b + start : b, part._code[i + 3] + (op == SelectValue ? start : 0));
                }
                int term = start + part.Count - 1;
                int multiplier = Append(0, literal: coefficients[axis]);
                int product = Append(34, term, multiplier);
                result = Append(32, result, product);
            }
            return Read(code.ToArray());
        }

        internal static EventNumberProgram? Compile(Settings nodes, Edge root, Func<string, int, Edge?> input,
            Func<Edge, int, Settings, EventNumberProgram?> external, string scope)
        {
            var code = new List<double>();
            var indices = new Dictionary<(string Id, int Port), int>();
            int Append(int op, double a = 0, double b = 0, double literal = 0)
            {
                if (code.Count / Stride >= MaximumInstructions) return -1;
                int index = code.Count / Stride;
                code.Add(op); code.Add(a); code.Add(b); code.Add(literal);
                return index;
            }
            int Import(EventNumberProgram program)
            {
                int first = code.Count / Stride;
                if (first + program.Count > MaximumInstructions) return -1;
                for (int i = 0; i < program._code.Length; i += Stride)
                {
                    int op = (int)program._code[i];
                    double a = program._code[i + 1], b = program._code[i + 2];
                    Append(op, HasFirstRegisterOperand(op) ? a + first : a, HasRegisterOperands(op) ? b + first : b, program._code[i + 3] + (op == SelectValue ? first : 0));
                }
                return first + program.Count - 1;
            }
            int Literal(double value) => Append(0, literal: value);
            int Op(int operation, int a, int b) => a < 0 || b < 0 ? -1 : Append(32 + operation, a, b);
            int Clamp01(int value)
            {
                int zero = Literal(0), one = Literal(1);
                return Op(4, Op(5, value, zero), one);
            }
            // A compact sampled curve uses 23 instructions, instead of a
            // chain of arithmetic hinges. Four times the previous resolution
            // leaves room for multiple response curves in one event program.
            int CurveProgram(int inputRegister, Settings node)
            {
                if (inputRegister < 0) return -1;
                if (ReadCurve(node) is not { } curve) return Clamp01(inputRegister);
                int rows = (CurveSamples + 2) / 3;
                if (code.Count / Stride + rows + 1 > MaximumInstructions) return -1;
                int first = code.Count / Stride;
                double Sample(int i) => Math.Clamp((double)curve.Sample((float)Math.Min(i, CurveSamples - 1) / (CurveSamples - 1)), 0, 1);
                for (int i = 0; i < CurveSamples; i += 3)
                {
                    double a = Sample(i), b = Sample(i + 1), c = Sample(i + 2);
                    if (!double.IsFinite(a) || !double.IsFinite(b) || !double.IsFinite(c)) return -1;
                    if (Append(CurveData, a, b, c) < 0) return -1;
                }
                return Append(CurveLookup, inputRegister, first, CurveSamples);
            }
            int Visit(Edge source)
            {
                string id = source.From;
                var key = (id, source.Output);
                if (indices.TryGetValue(key, out int known)) return known;
                if (!nodes.TryGetValue(id, out var raw) || raw.VariantType != Variant.Type.Dictionary) return -1;
                using var node = raw.AsGodotDictionary();
                int kind = node.GetValueOrDefault("kind", -1).AsInt32();
                // Mark in-progress nodes as invalid, even though graph compilation
                // normally rejects cyclic edges before reaching this method.
                indices[key] = -1;
                int result = -1;
                if (kind == EventValueKind)
                {
                    int metric = Math.Clamp(node.GetValueOrDefault("event_metric", 0).AsInt32(), 0, EventMetrics.Length - 1);
                    ulong seed = SeedFor(scope.Length == 0 ? id : scope + "/" + id, node.GetValueOrDefault("seed", 1L).AsInt64());
                    result = metric >= FirstTransformMetric
                        ? Append(PayloadRead, literal: TransformFields.FirstField + metric - FirstTransformMetric) :
                        metric >= FirstMaterialMetric ? Append(MaterialRead, literal: metric - FirstMaterialMetric) :
                        metric >= OriginalMetrics ? Append(PayloadRead, literal: metric - OriginalMetrics) :
                        metric == 5 ? Append(metric, (uint)seed, (uint)(seed >> 32)) :
                        Append(metric, literal: Finite(node.GetValueOrDefault("event_value", 1.0).AsDouble(), 1));
                }
                else if (kind == EventRandomNumberKind)
                {
                    int first = input(id, 0) is { } firstWire ? Visit(firstWire) :
                        Literal(Finite(node.GetValueOrDefault("random_min", 0.0).AsDouble(), 0));
                    int last = input(id, 1) is { } lastWire ? Visit(lastWire) :
                        Literal(Finite(node.GetValueOrDefault("random_max", 1.0).AsDouble(), 1));
                    ulong seed = SeedFor(scope.Length == 0 ? id : scope + "/" + id,
                        node.GetValueOrDefault("seed", 1L).AsInt64());
                    int fraction = Append(5, (uint)seed, (uint)(seed >> 32));
                    int levels = Math.Clamp(node.GetValueOrDefault("levels", 0).AsInt32(), 0, 256);
                    if (levels >= 2)
                    {
                        int count = Literal(levels), top = Literal(levels - 1);
                        int scaled = Op(2, fraction, count);
                        fraction = Op(3, Op(4, Op(13, scaled, scaled), top), top);
                    }
                    result = Op(0, first, Op(2, Op(1, last, first), fraction));
                }
                else if (kind == EventWeightedChoiceKind)
                {
                    int Operand(int port, string field, double fallback) => input(id, port) is { } wire
                        ? Visit(wire) : Literal(Finite(node.GetValueOrDefault(field, fallback).AsDouble(), fallback));
                    int zero = Literal(0), largest = zero;
                    var values = new int[4];
                    var weights = new int[4];
                    var cumulative = new int[4];
                    for (int i = 0; i < values.Length; i++)
                    {
                        values[i] = Operand(i * 2, "choice_" + i, (i + 1) / 4.0);
                        weights[i] = Op(5, Operand(i * 2 + 1, "weight_" + i, 1), zero);
                        largest = Op(5, largest, weights[i]);
                    }
                    // Normalize first to avoid overflowing when large dynamic
                    // weights are added. All-zero or missing weights remain
                    // missing, and zero-weight choices can never be selected.
                    int total = zero;
                    for (int i = 0; i < values.Length; i++)
                    {
                        weights[i] = Op(3, weights[i], largest);
                        total = cumulative[i] = Op(0, total, weights[i]);
                    }
                    ulong seed = SeedFor(scope.Length == 0 ? id : scope + "/" + id,
                        node.GetValueOrDefault("seed", 1L).AsInt64());
                    int random = Append(5, (uint)seed, (uint)(seed >> 32));
                    int chosen = Op(3, zero, zero); // missing fallback
                    for (int i = values.Length - 1; i >= 0; i--)
                    {
                        int eligible = Op(2, Op(29, weights[i], zero),
                            Op(27, random, Op(3, cumulative[i], total)));
                        chosen = eligible < 0 || values[i] < 0 || chosen < 0 ? -1 :
                            Append(SelectValue, eligible, values[i], chosen);
                    }
                    result = chosen;
                }
                else if (kind == EventMathKind)
                {
                    int Operand(int port, string key, double fallback) => input(id, port) is { } wire
                        ? Visit(wire) : Append(0, literal: Finite(node.GetValueOrDefault(key, fallback).AsDouble(), fallback));
                    int a = Operand(0, "a", 0), b = Operand(1, "b", 1);
                    int op = Math.Clamp(node.GetValueOrDefault("operation", 0).AsInt32(), 0, EventMathOperations.Length - 1);
                    if (a >= 0 && b >= 0) result = Append(32 + op, a, b);
                }
                else if (kind == EventCurveKind || kind == EventRemapKind)
                {
                    int Operand(int port, string key, double fallback) => input(id, port) is { } wire
                        ? Visit(wire) : Literal(Finite(node.GetValueOrDefault(key, fallback).AsDouble(), fallback));
                    if (kind == EventCurveKind)
                        result = CurveProgram(Operand(0, "curve_position", .5), node);
                    else
                    {
                        int value = Operand(0, "a", 0), first = Operand(1, "b", 0), last = Operand(2, "c", 1);
                        int start = Operand(3, "d", 0), end = Operand(4, "e", 1);
                        int fraction = Op(3, Op(1, value, first), Op(1, last, first));
                        if (node.GetValueOrDefault("clamp_range", true).AsBool()) fraction = Clamp01(fraction);
                        // Invalid/missing values and zero-length input ranges
                        // remain missing, rather than silently triggering an effect.
                        result = Op(0, start, Op(2, Op(1, end, start), fraction));
                    }
                }
                else if (external(source, kind, node) is { } program) result = Import(program);
                indices[key] = result;
                return result;
            }
            return Visit(root) >= 0 ? Read(code.ToArray()) : null;
        }
    }

    internal static readonly string[] EventMetrics =
    [
        "Constant", "Event energy", "Impact speed", "Repetition index", "Occurrence time (s)", "Seeded random 0–1",
        "Position X", "Position Y", "Position Z", "Normal X", "Normal Y", "Normal Z",
        "Velocity X", "Velocity Y", "Velocity Z", "Source event time (s)",
        "Event value / X / R", "Event value Y / G", "Event value Z / B", "Event value W / A",
        "Event value type (1 number, 2 bool, 3 vec2, 4 vec3, 5 color, 6 vec4, 7 transform2D, 8 transform3D)",
        "Recorded material VFX family", "Recorded material surface index",
        "Transform origin X", "Transform origin Y", "Transform origin Z",
        "Transform X axis X", "Transform X axis Y", "Transform X axis Z",
        "Transform Y axis X", "Transform Y axis Y", "Transform Y axis Z",
        "Transform Z axis X", "Transform Z axis Y", "Transform Z axis Z"
    ];

    // The original static math operation indices are preserved. The last seven
    // operations provide numeric predicates, an explicit missing-data fallback, and coherent seeded noise.
    private static readonly Lazy<string[]> EventOperationNames = new(() =>
        [.. MathOperations, .. CompareOperations, "Use B if A is missing", "Seeded noise A (coordinate), B (seed)"]);
    internal static string[] EventMathOperations => EventOperationNames.Value;

    private static double EventMath(int op, double a, double b)
    {
        if (op == 33) return double.IsFinite(a) ? a : b;
        if (!double.IsFinite(a)) return double.NaN;
        bool unary = op is 7 or 9 or 10 or 11 or 12 or 13 or 14 or 15 or 16 or 18 or 19 or 20 or 24 or 25 or 26;
        if (!unary && !double.IsFinite(b)) return double.NaN;
        static double WrapValue(double x, double y)
        {
            double period = Math.Abs(y);
            if (period <= 0 || !double.IsFinite(period)) return double.NaN;
            double result = x % period;
            return result < 0 ? result + period : result;
        }
        static double Smooth(double x) { x = Math.Clamp(x, 0, 1); return x * x * (3 - 2 * x); }
        return op switch
        {
            0 => a + b, 1 => a - b, 2 => a * b, 3 => b == 0 ? double.NaN : a / b,
            4 => Math.Min(a, b), 5 => Math.Max(a, b), 6 => Math.Pow(a, b), 7 => Math.Abs(a),
            8 => b == 0 ? double.NaN : a % b, 9 => a < 0 ? double.NaN : Math.Sqrt(a),
            10 => a <= 0 ? double.NaN : Math.Log(a), 11 => Math.Sin(a), 12 => Math.Cos(a),
            13 => Math.Floor(a), 14 => Math.Ceiling(a), 15 => Math.Round(a, MidpointRounding.AwayFromZero),
            16 => Math.Tan(a), 17 => Math.Atan2(a, b), 18 => Math.Exp(a), 19 => a - Math.Floor(a), 20 => Math.Sign(a),
            21 => WrapValue(a, b), 22 => Math.Abs(b) - Math.Abs(Math.Abs(b) - WrapValue(a, Math.Abs(b) * 2)),
            23 => a >= b ? 1 : 0, 24 => Smooth(a), 25 => a * (Math.PI / 180), 26 => a * (180 / Math.PI),
            27 => a < b ? 1 : 0, 28 => a <= b ? 1 : 0, 29 => a > b ? 1 : 0, 30 => a >= b ? 1 : 0,
            31 => a == b ? 1 : 0, 32 => a != b ? 1 : 0,
            34 => SeededValueNoise(a, b),
            _ => double.NaN
        };
    }

    // Coherent one-dimensional value noise: the coordinate and signed integer seed
    // determine the sample independently of playback order and event identity.
    private static double SeededValueNoise(double coordinate, double seed)
    {
        if (Math.Abs(coordinate) > 4503599627370495d || seed < int.MinValue || seed > int.MaxValue)
            return double.NaN;
        long cell = (long)Math.Floor(coordinate);
        long integerSeed = (long)Math.Truncate(seed);
        static double Lattice(long cell, long seed)
        {
            unchecked
            {
                ulong hash = ((ulong)cell + 0x9e3779b97f4a7c15UL) ^ ((ulong)seed * 0xbf58476d1ce4e5b9UL);
                hash = (hash ^ (hash >> 30)) * 0xbf58476d1ce4e5b9UL;
                hash = (hash ^ (hash >> 27)) * 0x94d049bb133111ebUL;
                hash ^= hash >> 31;
                return (hash >> 11) * (1.0 / 9007199254740992.0);
            }
        }
        double t = coordinate - cell;
        t = t * t * (3 - 2 * t);
        double first = Lattice(cell, integerSeed);
        return first + (Lattice(cell + 1, integerSeed) - first) * t;
    }

    internal sealed class EventTupleProgram
    {
        private const int MaximumInstructions = MaximumNodes * 4;
        private readonly EventNumberProgram[] _parts;
        internal int Count => _parts.Length;
        private EventTupleProgram(EventNumberProgram[] parts) => _parts = parts;

        internal static EventTupleProgram? Create(EventNumberProgram[] parts)
        {
            if (parts.Length is not (3 or 4)) return null;
            int total = 0;
            foreach (var part in parts)
                if ((total += part.Count) > MaximumInstructions) return null;
            return new EventTupleProgram((EventNumberProgram[])parts.Clone());
        }
        internal static EventTupleProgram? Select(EventNumberProgram condition, EventTupleProgram? yes,
            EventTupleProgram? no, int dimensions)
        {
            var parts = new EventNumberProgram[dimensions];
            for (int i = 0; i < dimensions; i++)
            {
                var part = EventNumberProgram.Choose(condition, yes?.Component(i) ?? EventNumberProgram.Missing,
                    no?.Component(i) ?? EventNumberProgram.Missing);
                if (part == null) return null;
                parts[i] = part;
            }
            return Create(parts);
        }

        internal static EventTupleProgram? GradientAt(EventNumberProgram input, Gradient? gradient)
        {
            var parts = new EventNumberProgram[4];
            for (int i = 0; i < parts.Length; i++)
            {
                var part = EventNumberProgram.GradientChannel(input, gradient, i);
                if (part == null) return null;
                parts[i] = part;
            }
            return Create(parts);
        }

        internal static EventTupleProgram? Transform(EventTupleProgram vector, Transform3D transform, bool direction)
        {
            if (vector.Count != 3 || !transform.Basis.X.IsFinite() || !transform.Basis.Y.IsFinite() ||
                !transform.Basis.Z.IsFinite() || !transform.Origin.IsFinite()) return null;
            var parts = new EventNumberProgram[3];
            for (int axis = 0; axis < 3; axis++)
            {
                var row = new Vector3(transform.Basis.X[axis], transform.Basis.Y[axis], transform.Basis.Z[axis]);
                if (EventNumberProgram.Affine(vector, row, direction ? 0 : transform.Origin[axis]) is not { } part)
                    return null;
                parts[axis] = part;
            }
            return Create(parts);
        }
        // All operations compile into the same scalar instructions as ordinary
        // event math. Zero-length normalization / projection is deliberately
        // missing, not an arbitrary unit direction. Tuple and scalar instruction
        // budgets are enforced before a compiled result is returned.
        internal static EventTupleProgram? VectorMath(EventTupleProgram? first, EventTupleProgram? second,
            EventNumberProgram? factor, int operation)
        {
            if (first?.Count != 3 || (operation is not (5 or 6 or 13 or 14 or 15 or 16 or 17 or 18) && second?.Count != 3))
                return null;
            var parts = new EventNumberProgram[3];
            for (int axis = 0; axis < 3; axis++)
            {
                var e = new EventNumberProgram.Expression();
                int A(int i) => e.Import(first.Component(i));
                int B(int i) => e.Import(second?.Component(i));
                int a = A(axis);
                int Projection()
                {
                    int numerator = e.Dot(A, B), denominator = e.Dot(B, B);
                    return e.Op(2, B(axis), e.Op(3, numerator, denominator));
                }
                int result = operation switch
                {
                    0 => e.Op(0, a, B(axis)),
                    1 => e.Op(1, a, B(axis)),
                    2 => e.Op(2, a, B(axis)),
                    3 => e.Op(3, a, B(axis)),
                    4 => e.Cross(A, B, axis),
                    5 => e.Op(3, a, e.Length(A)),
                    6 => e.Op(2, a, e.Import(factor)),
                    7 => e.Mix(a, B(axis), e.Import(factor)),
                    8 => e.Op(4, a, B(axis)),
                    9 => e.Op(5, a, B(axis)),
                    10 => e.Op(1, a, e.Op(2, e.Literal(2), Projection())),
                    11 => Projection(),
                    12 => e.Op(1, a, Projection()),
                    13 => e.Op(1, e.Literal(0), a),
                    14 => e.Unary(7, a),
                    15 => e.Unary(13, a),
                    16 => e.Unary(14, a),
                    17 => e.Unary(15, a),
                    18 => e.Unary(20, a),
                    _ => -1
                };
                if (e.Finish(result) is not { } part) return null;
                parts[axis] = part;
            }
            return Create(parts);
        }

        internal static EventNumberProgram? MeasureVector(EventTupleProgram? first, EventTupleProgram? second, int operation)
        {
            if (first?.Count != 3 || (operation is not (0 or 3) && second?.Count != 3)) return null;
            var e = new EventNumberProgram.Expression();
            int A(int i) => e.Import(first.Component(i));
            int B(int i) => e.Import(second?.Component(i));
            var difference = new[] { -1, -1, -1 };
            var cross = new[] { -1, -1, -1 };
            int D(int i) => difference[i] >= 0 ? difference[i] : difference[i] = e.Op(1, A(i), B(i));
            int C(int i) => cross[i] >= 0 ? cross[i] : cross[i] = e.Cross(A, B, i);
            int result = operation switch
            {
                0 => e.Length(A),
                1 => e.Length(D),
                2 => e.Dot(A, B),
                3 => e.Dot(A, A),
                4 => e.Dot(D, D),
                // atan2(length(cross), dot) is stable near both 0 and 180 degrees.
                // Normalize the arguments by the product of lengths to make
                // a zero input missing rather than give it a fabricated angle.
                5 => Angle(),
                _ => -1
            };
            int Angle()
            {
                int scale = e.Op(2, e.Length(A), e.Length(B));
                int sine = e.Op(3, e.Length(C), scale);
                int cosine = e.Op(3, e.Dot(A, B), scale);
                return e.Unary(26, e.Op(17, sine, cosine));
            }
            return e.Finish(result);
        }

        internal static EventTupleProgram? ColorMath(EventTupleProgram? first, EventTupleProgram? second,
            EventNumberProgram? factor, int operation)
        {
            if (first?.Count != 4 || second?.Count != 4) return null;
            var parts = new EventNumberProgram[4];
            for (int i = 0; i < parts.Length; i++)
            {
                var e = new EventNumberProgram.Expression();
                int a = e.Import(first.Component(i)), b = e.Import(second.Component(i));
                int result = operation switch
                {
                    0 => e.Mix(a, b, e.Import(factor)),
                    1 => e.Op(2, a, b),
                    2 => e.Op(0, a, b),
                    3 => e.Op(1, a, b),
                    _ => -1
                };
                if (e.Finish(result) is not { } part) return null;
                parts[i] = part;
            }
            return Create(parts);
        }

        internal EventNumberProgram? Component(int index) => index >= 0 && index < _parts.Length ? _parts[index] : null;
        internal Godot.Collections.Array ToData()
        {
            var data = new Godot.Collections.Array();
            foreach (var part in _parts) data.Add(part.ToData());
            return data;
        }
        internal static EventTupleProgram? Read(Variant raw, int expected)
        {
            if (raw.VariantType != Variant.Type.Array) return null;
            using var data = raw.AsGodotArray();
            if (data.Count != expected) return null;
            var parts = new EventNumberProgram[expected];
            for (int i = 0; i < parts.Length; i++)
            {
                if (data[i].VariantType != Variant.Type.PackedFloat64Array ||
                    EventNumberProgram.Read(data[i].AsFloat64Array()) is not { } part) return null;
                parts[i] = part;
            }
            return Create(parts);
        }
        private bool Sample(Span<double> values, double at, int repetition, SceneCue? scene)
        {
            if (values.Length != _parts.Length) return false;
            for (int i = 0; i < values.Length; i++)
            {
                values[i] = _parts[i].Evaluate(at, repetition, scene);
                if (!double.IsFinite(values[i])) return false;
            }
            return true;
        }
        internal Vector3? VectorAt(double at, int repetition, SceneCue? scene)
        {
            Span<double> values = stackalloc double[3];
            return Sample(values, at, repetition, scene) ? new Vector3(
                (float)Math.Clamp(values[0], -100000, 100000), (float)Math.Clamp(values[1], -100000, 100000),
                (float)Math.Clamp(values[2], -100000, 100000)) : null;
        }
        internal Color? ColorAt(double at, int repetition, SceneCue? scene)
        {
            Span<double> values = stackalloc double[4];
            return Sample(values, at, repetition, scene) ? new Color(
                (float)Math.Clamp(values[0], 0, 8), (float)Math.Clamp(values[1], 0, 8),
                (float)Math.Clamp(values[2], 0, 8), (float)Math.Clamp(values[3], 0, 1)) : null;
        }
    }

    internal readonly record struct EventCondition(EventNumberProgram Program, bool Accepted, EventStage? Stage = null)
    {
        internal bool Matches(double occurrence, int repetition, SceneCue? context, double? origin = null)
        {
            double value = Program.Evaluate(Stage is { } stage && origin.HasValue ? stage.Occurrence(origin.Value, repetition) : occurrence,
                Stage?.Repetition(repetition) ?? repetition, context);
            // Missing or invalid payloads do not fire either branch. An explicit
            // fallback math node can supply a value when that behavior is desired.
            return double.IsFinite(value) && (value > 0) == Accepted;
        }
    }
}

using System;
using System.Threading;
using System.Threading.Tasks;
using Lua;
using Lua.CodeAnalysis;
using Lua.Runtime;

namespace OpenSkylines.Scripting
{
    /// <summary>
    /// Bounds the strings <c>..</c> builds (issue #511). The interpreter
    /// concatenates in one instruction, and doubling a string thirty times
    /// takes some hundred instructions, too few for the instruction hook to
    /// notice before the string holds a gigabyte. So every chunk is
    /// compiled, then each CONCAT in it (and in every function it defines)
    /// is followed by a probe: a load of a key into a scratch register past
    /// the function's own, and an index of the result with it. Indexing a
    /// string goes to the string metatable's <c>__index</c>, which
    /// <see cref="Install"/> replaces: for the probe key it refuses a string
    /// longer than <see cref="LuaBudget.MaxStringLength"/> and charges the
    /// copy; for any other key it answers from the string library as before.
    /// The string metatable is hidden (<c>__metatable</c>), so a script
    /// cannot put the old <c>__index</c> back. Jumps, line numbers and
    /// locals' ranges are moved for the inserted instructions.
    ///
    /// Unity-free: tested in .NET (LuaLimitsTests).
    /// </summary>
    public static class LuaConcatGuard
    {
        /// <summary>The key the probe indexes with; a script that indexes a string with it only runs the check.</summary>
        public const string ProbeKey = "\u0000openskylines.concat";

        /// <summary>Compiles <paramref name="source"/> with the probes in: the closure to run.</summary>
        public static LuaClosure Load(LuaState state, string source, string chunkName, LuaTable env)
        {
            LuaClosure compiled = state.Load(source.AsSpan(), chunkName, env);
            return new LuaClosure(state, Rewrite(compiled.Proto), env);
        }

        /// <summary>Runs a chunk compiled with <see cref="Load"/>.</summary>
        public static ValueTask<LuaValue[]> DoStringAsync(LuaState state, string source, string chunkName, CancellationToken ct) =>
            state.ExecuteAsync(Load(state, source, chunkName, state.Environment), ct);

        /// <summary>
        /// Replaces the string metatable's <c>__index</c> and hides the
        /// metatable. Call once the string library is open (and changed).
        /// </summary>
        public static void Install(LuaState state, LuaTable stringLib, LuaBudget budget)
        {
            LuaValue[] got = state.DoStringAsync("return getmetatable('')", "concat guard").AsTask().GetAwaiter().GetResult();
            if (got.Length == 0 || !got[0].TryRead(out LuaTable meta))
            {
                throw new InvalidOperationException("the interpreter has no string metatable");
            }

            meta["__index"] = new LuaFunction("string.__index", (context, ct) =>
            {
                LuaValue key = context.HasArgument(1) ? context.GetArgument(1) : LuaValue.Nil;
                if (key.Type == LuaValueType.String && key.Read<string>() == ProbeKey)
                {
                    LuaValue value = context.GetArgument(0);
                    if (value.Type == LuaValueType.String)
                    {
                        int length = value.Read<string>().Length;
                        if (length > LuaBudget.MaxStringLength)
                        {
                            throw new LuaRuntimeException(context.State,
                                $"'..' built a string of {length} characters; at most {LuaBudget.MaxStringLength}", 1);
                        }

                        budget.Charge(length >> 6); // the copy
                    }

                    return new ValueTask<int>(context.Return(LuaValue.Nil));
                }

                return new ValueTask<int>(context.Return(key.Type == LuaValueType.Nil ? LuaValue.Nil : stringLib[key]));
            });
            meta["__metatable"] = false;
        }

        /// <summary>The prototype with a probe after each CONCAT, its children rewritten too.</summary>
        public static Prototype Rewrite(Prototype p)
        {
            ReadOnlySpan<Instruction> code = p.Code;
            ReadOnlySpan<Prototype> childSpan = p.ChildPrototypes;
            var children = new Prototype[childSpan.Length];
            for (int i = 0; i < children.Length; i++)
            {
                children[i] = Rewrite(childSpan[i]);
            }

            int concats = 0;
            foreach (Instruction ins in code)
            {
                if (ins.OpCode == OpCode.Concat) concats++;
            }

            LuaValue[] oldConstants = p.Constants.ToArray();
            if (concats == 0)
            {
                return new Prototype(p.ChunkName, p.LineDefined, p.LastLineDefined, p.ParameterCount, p.MaxStackSize, p.HasVariableArguments,
                    oldConstants, code.ToArray(), children, p.LineInfo.ToArray(), p.LocalVariables.ToArray(), p.UpValues.ToArray());
            }

            int scratch = p.MaxStackSize;
            if (scratch >= Instruction.MaxArgA)
            {
                throw new LuaCompileGuardException($"{p.ChunkName}: a function there uses too many registers");
            }

            var constants = new LuaValue[oldConstants.Length + 1];
            Array.Copy(oldConstants, constants, oldConstants.Length);
            int key = oldConstants.Length;
            constants[key] = ProbeKey;

            // Where each old instruction lands (and one past the end).
            var at = new int[code.Length + 1];
            int n = 0;
            for (int i = 0; i < code.Length; i++)
            {
                at[i] = n;
                n += code[i].OpCode == OpCode.Concat ? 3 : 1;
            }

            at[code.Length] = n;
            var newCode = new Instruction[n];
            ReadOnlySpan<int> lines = p.LineInfo;
            var newLines = new int[lines.Length == code.Length ? n : lines.Length];
            for (int i = 0; i < code.Length; i++)
            {
                Instruction ins = code[i];
                int to = at[i];
                switch (ins.OpCode)
                {
                    case OpCode.Jmp:
                    case OpCode.ForLoop:
                    case OpCode.ForPrep:
                    case OpCode.TForLoop:
                        int target = i + 1 + ins.SBx;
                        ins.SBx = at[target] - (to + 1);
                        break;
                }

                newCode[to] = ins;
                if (ins.OpCode == OpCode.Concat)
                {
                    newCode[to + 1] = Instruction.LoadK((byte)scratch, (uint)key);
                    newCode[to + 2] = Instruction.GetTable((byte)scratch, (ushort)ins.A, (ushort)scratch);
                }

                if (lines.Length == code.Length)
                {
                    int line = lines[i];
                    newLines[to] = line;
                    if (ins.OpCode == OpCode.Concat)
                    {
                        newLines[to + 1] = line;
                        newLines[to + 2] = line;
                    }
                }
            }

            if (lines.Length != code.Length)
            {
                lines.CopyTo(newLines);
            }

            LocalVariable[] locals = p.LocalVariables.ToArray();
            for (int i = 0; i < locals.Length; i++)
            {
                locals[i].StartPc = at[Math.Min(Math.Max(0, locals[i].StartPc), code.Length)];
                locals[i].EndPc = at[Math.Min(Math.Max(0, locals[i].EndPc), code.Length)];
            }

            return new Prototype(p.ChunkName, p.LineDefined, p.LastLineDefined, p.ParameterCount, scratch + 1, p.HasVariableArguments,
                constants, newCode, children, newLines, locals, p.UpValues.ToArray());
        }
    }

    /// <summary>A chunk could not be prepared for the sandbox (<see cref="LuaConcatGuard"/>).</summary>
    public sealed class LuaCompileGuardException : Exception
    {
        public LuaCompileGuardException(string message) : base(message)
        {
        }
    }
}

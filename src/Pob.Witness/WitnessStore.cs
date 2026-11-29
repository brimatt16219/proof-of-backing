using Pob.Core;
using Pob.Core.Formats;

namespace Pob.Witness;

/// <summary>
/// A witness's state file, locked while it is open so that two runs cannot co-sign different logs at once.
/// </summary>
public sealed class WitnessStore : IDisposable
{
    private readonly string _path;
    private readonly FileStream _lock;

    private WitnessStore(string path, FileStream @lock, WitnessState state)
    {
        _path = path;
        _lock = @lock;
        State = state;
    }

    /// <summary>The current state.</summary>
    public WitnessState State { get; private set; }

    /// <summary>Opens the state of a witness, or starts an empty one.</summary>
    /// <exception cref="PobException">With <see cref="ErrorCodes.WitnessState"/> when the file belongs to another witness.</exception>
    /// <exception cref="IOException">When another run holds the lock.</exception>
    public static WitnessStore Open(string path, string witnessId)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var @lock = new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        try
        {
            var state = File.Exists(path) ? WitnessState.Parse(File.ReadAllBytes(path)) : new WitnessState(witnessId, []);
            return state.WitnessId == witnessId
                ? new WitnessStore(path, @lock, state)
                : throw new PobException(ErrorCodes.WitnessState, $"The state file belongs to witness {state.WitnessId}.");
        }
        catch
        {
            @lock.Dispose();
            throw;
        }
    }

    /// <summary>What is remembered about a program, or null.</summary>
    public WitnessedProgram? Find(string programId) => State.Programs.FirstOrDefault(p => p.ProgramId == programId);

    /// <summary>Remembers a program and writes the file in one step, flushed to disk.</summary>
    public void Save(WitnessedProgram program)
    {
        ArgumentNullException.ThrowIfNull(program);
        var others = State.Programs.Where(p => p.ProgramId != program.ProgramId);
        var next = State with { Programs = [.. others.Append(program).OrderBy(p => p.ProgramId, StringComparer.Ordinal)] };
        var temporary = _path + ".tmp";
        using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            stream.Write(next.ToCanonicalJson());
            stream.Flush(flushToDisk: true);
        }
        File.Move(temporary, _path, overwrite: true);
        State = next;
    }

    /// <inheritdoc />
    public void Dispose() => _lock.Dispose();
}

using System.Text;

namespace Orleans;

/// <summary>
/// Builds an encoded grain key from typed parts. Parts are separated by <c>|</c>;
/// any <c>|</c> or <c>\</c> inside a string part is escaped with <c>\</c>.
/// </summary>
public sealed class TypedGrainKeyWriter
{
    private readonly StringBuilder _builder = new();

    private TypedGrainKeyWriter()
    {
    }

    /// <summary>Creates a writer for a <typeparamref name="TKey"/>, starting with the key's name.</summary>
    public static TypedGrainKeyWriter Create<TKey>() where TKey : ITypedGrainKey<TKey> =>
        new TypedGrainKeyWriter().Write(GrainKeyFormat.GetValidName<TKey>());

    /// <summary>Creates a writer without a name. Used to test the part encoding.</summary>
    internal static TypedGrainKeyWriter Create() => new();

    /// <summary>The number of parts written so far, including the name.</summary>
    public int PartCount { get; private set; }

    /// <summary>Writes a string as the next part, escaping any <c>|</c> or <c>\</c> in it.</summary>
    public TypedGrainKeyWriter Write(string part)
    {
        ArgumentNullException.ThrowIfNull(part);

        if (PartCount > 0)
        {
            _builder.Append(GrainKeyFormat.Delimiter);
        }

        GrainKeyFormat.AppendEscaped(_builder, part);
        PartCount++;
        return this;
    }

    /// <summary>Writes a <see cref="Guid"/> in its hyphenated form (<c>D</c>) as the next part.</summary>
    public TypedGrainKeyWriter Write(Guid part) => Write(GrainKeyFormat.Format(part));

    /// <summary>Writes an <see cref="int"/> as the next part.</summary>
    public TypedGrainKeyWriter Write(int part) => Write(GrainKeyFormat.Format(part));

    /// <summary>Writes a <see cref="long"/> as the next part.</summary>
    public TypedGrainKeyWriter Write(long part) => Write(GrainKeyFormat.Format(part));

    /// <summary>Writes a <see cref="bool"/> as <c>true</c> or <c>false</c> as the next part.</summary>
    public TypedGrainKeyWriter Write(bool part) => Write(GrainKeyFormat.Format(part));

    /// <summary>Writes a <see cref="DateTime"/> in the round-trip format (<c>O</c>) as the next part.</summary>
    public TypedGrainKeyWriter Write(DateTime part) => Write(GrainKeyFormat.Format(part));

    /// <summary>Writes a <see cref="DateTimeOffset"/> in the round-trip format (<c>O</c>) as the next part.</summary>
    public TypedGrainKeyWriter Write(DateTimeOffset part) => Write(GrainKeyFormat.Format(part));

    /// <summary>Writes a <see cref="DateOnly"/> in the round-trip format (<c>O</c>) as the next part.</summary>
    public TypedGrainKeyWriter Write(DateOnly part) => Write(GrainKeyFormat.Format(part));

    /// <summary>Writes a <see cref="TimeOnly"/> in the round-trip format (<c>O</c>) as the next part.</summary>
    public TypedGrainKeyWriter Write(TimeOnly part) => Write(GrainKeyFormat.Format(part));

    /// <summary>Writes a <see cref="TimeSpan"/> in the constant format (<c>c</c>) as the next part.</summary>
    public TypedGrainKeyWriter Write(TimeSpan part) => Write(GrainKeyFormat.Format(part));

    /// <summary>Writes the member name of a <typeparamref name="TEnum"/> as the next part.</summary>
    public TypedGrainKeyWriter Write<TEnum>(TEnum part) where TEnum : struct, Enum => Write(GrainKeyFormat.Format(part));

    /// <summary>Returns the encoded key. A key must have at least one part.</summary>
    public string Build()
    {
        if (PartCount == 0)
        {
            throw new InvalidOperationException("A grain key must contain at least one part.");
        }

        return _builder.ToString();
    }

    /// <summary>Returns what has been written so far. Unlike <see cref="Build"/>, it doesn't require any parts.</summary>
    public override string ToString() => _builder.ToString();

    /// <summary>Returns the encoded key, like <see cref="Build"/>.</summary>
    public static implicit operator string(TypedGrainKeyWriter writer) => writer.Build();
}

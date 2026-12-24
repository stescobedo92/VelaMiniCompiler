using System.Data.Common;
using Vela.Runtime;

namespace Vela.DuckDb;

/// <summary>
/// Reads the errors of DuckDB. It has no numbers for them: the text starts with a class, such as <c>Constraint Error:</c>.
/// The error type of the C interface is empty for a statement that DuckDB cannot prepare, so it is not enough.
/// </summary>
internal static class DuckFailure
{
    private const string End = " Error: ";

    /// <summary>Creates the failure for a text of the C interface.</summary>
    public static VelaRuntimeException Create(string? message)
    {
        message = string.IsNullOrWhiteSpace(message) ? "DuckDB did not explain the error." : message.TrimEnd();
        var (kind, code) = Classify(message);
        return new VelaDatabaseException(message, kind, code);
    }

    /// <summary>Tells whether DuckDB stopped because the program cancelled the operation.</summary>
    public static bool IsInterruption(string message) => ReadClass(message) == "INTERRUPT";

    public static (string Kind, string Code) Classify(DbException error) => Classify(error.Message);

    private static (string Kind, string Code) Classify(string message)
    {
        var code = ReadClass(message);
        return (code switch
        {
            "Constraint" or "TransactionContext" => ReadConstraint(message),
            "Parser" or "Syntax" or "Binder" or "Catalog" => VelaDatabaseException.Syntax,
            "IO" or "Connection" or "FATAL" or "Fatal" => VelaDatabaseException.Unavailable,
            _ => VelaDatabaseException.Other
        }, code);
    }

    private static string ReadConstraint(string message)
    {
        if (Has("duplicate key") || Has("unique constraint") || Has("primary key constraint"))
        {
            return VelaDatabaseException.Unique;
        }

        return Has("NOT NULL constraint") ? VelaDatabaseException.NotNull
            : Has("CHECK constraint") ? VelaDatabaseException.Check
            : Has("foreign key") ? VelaDatabaseException.ForeignKey
            : Has("conflict") ? VelaDatabaseException.Busy
            : VelaDatabaseException.Other;

        bool Has(string text) => message.Contains(text, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Reads the text before " Error: ". An error of the open function has the name of the function before it.</summary>
    private static string ReadClass(string message)
    {
        var end = message.IndexOf(End, StringComparison.Ordinal);
        if (end <= 0)
        {
            return "";
        }

        var start = message.LastIndexOf(": ", end - 1, StringComparison.Ordinal);
        return message[(start < 0 ? 0 : start + 2)..end];
    }
}

using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace JobTracker.Data.Security;

public static class EncryptedPropertyExtensions
{
    internal const string Annotation = "JobTracker:Encrypted";

    /// <summary>
    /// Marks a string property as encrypted at rest. The DbContext encrypts it on every save and decrypts it on every
    /// read, so services always see plain text and the database never does. The column must be a text type that
    /// can hold the envelope (see <see cref="FieldCipher"/>), and it can no longer be searched, sorted, or indexed in SQL.
    /// </summary>
    public static PropertyBuilder<T> IsEncrypted<T>(this PropertyBuilder<T> property)
    {
        ArgumentNullException.ThrowIfNull(property);
        return property.HasAnnotation(Annotation, true);
    }
}

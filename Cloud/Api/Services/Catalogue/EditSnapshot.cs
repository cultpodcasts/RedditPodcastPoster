using System.Text.Json;

namespace Api.Services.Catalogue;

/// <summary>
/// An item's fields as text, taken before and after a curator's change is applied, to tell an edit that changes
/// nothing (#1937 D10). It only reports: what is written is still decided by the repository.
/// </summary>
public static class EditSnapshot
{
    public static string Of<T>(T item) where T : class => JsonSerializer.Serialize(item);
}

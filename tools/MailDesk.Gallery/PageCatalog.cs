using System.Reflection;
using System.Text.RegularExpressions;
using System.Windows.Controls;

namespace MailDesk.Gallery;

/// <summary>一個 Gallery 頁面。</summary>
public sealed record GalleryPage(Type Type, GalleryPageAttribute Attribute)
{
    public string Id => Attribute.Id;

    public string Category => Attribute.Category;

    public string Title => Attribute.Title;

    public UserControl Create() => (UserControl)Activator.CreateInstance(Type)!;
}

internal static partial class PageCatalog
{
    /// <summary>找出組件中所有的頁面並依分類與順序排列。設定錯誤的頁面讓 Gallery 直接無法啟動，而不是靜默消失。</summary>
    public static IReadOnlyList<GalleryPage> Discover(Assembly assembly)
    {
        GalleryPage[] pages = [.. assembly.GetTypes()
            .Select(type => (Type: type, Attribute: type.GetCustomAttribute<GalleryPageAttribute>()))
            .Where(candidate => candidate.Attribute is not null)
            .Select(candidate => new GalleryPage(candidate.Type, candidate.Attribute!))];

        List<string> problems = [];
        foreach (GalleryPage page in pages)
        {
            if (!typeof(UserControl).IsAssignableFrom(page.Type) || page.Type.IsAbstract || page.Type.GetConstructor(Type.EmptyTypes) is null)
            {
                problems.Add($"{page.Type.FullName} must be a non-abstract UserControl with a public parameterless constructor.");
            }

            if (!IdPattern().IsMatch(page.Id))
            {
                problems.Add($"{page.Type.FullName} has the page id '{page.Id}'; use lower-case letters, digits and hyphens.");
            }
        }

        problems.AddRange(pages.GroupBy(page => page.Id).Where(group => group.Count() > 1)
            .Select(group => $"The page id '{group.Key}' is used by {string.Join(", ", group.Select(page => page.Type.FullName))}."));
        if (problems.Count > 0)
        {
            throw new InvalidOperationException("Invalid gallery pages:" + Environment.NewLine + string.Join(Environment.NewLine, problems));
        }

        return [.. pages
            .GroupBy(page => page.Category)
            .OrderBy(group => group.Min(page => page.Attribute.Order))
            .ThenBy(group => group.Key, StringComparer.Ordinal)
            .SelectMany(group => group.OrderBy(page => page.Attribute.Order).ThenBy(page => page.Id, StringComparer.Ordinal))];
    }

    [GeneratedRegex("^[a-z0-9]+(-[a-z0-9]+)*$")]
    private static partial Regex IdPattern();
}

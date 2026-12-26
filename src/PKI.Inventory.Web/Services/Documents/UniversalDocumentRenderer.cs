using System.Text.RegularExpressions;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using Microsoft.EntityFrameworkCore;
using PKI.Inventory.Web.Data;

namespace PKI.Inventory.Web.Services.Documents;

/// <summary>Renders the agreed Russian marker grammar and recursively expands composition tables.</summary>
public sealed class UniversalDocumentRenderer(IDbContextFactory<PkiDbContext> dbFactory)
{
    private static readonly Regex CollectionMarker = new(@"\{\{(?<owner>Изделие|Элемент)\.(?<path>Состав(?:\[ТипПКИ=""[^""]+""\])?(?:\.Состав(?:\[ТипПКИ=""[^""]+""\])?)*)\}\}", RegexOptions.Compiled);

    public async Task<byte[]> RenderAsync(Guid rootItemId, string templatePath, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var rootRows = await LoadItemRowsAsync(db, [rootItemId], cancellationToken);
        var root = rootRows.SingleOrDefault();
        if (root is null) throw new InvalidOperationException("Выбранное изделие не найдено в реестре.");

        // Load only the selected product tree, level by level. This avoids scanning every item
        // and every composition position in the database for each generated document.
        var itemMap = new Dictionary<Guid, ItemRow> { [root.Id] = root };
        var byParent = new Dictionary<Guid, List<CompositionPosition>>();
        var pendingParents = new List<Guid> { rootItemId };
        var processedParents = new HashSet<Guid>();
        while (pendingParents.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var currentParents = pendingParents.Where(processedParents.Add).ToArray();
            if (currentParents.Length == 0) break;
            var levelPositions = await db.CompositionPositions.AsNoTracking()
                .Where(x => currentParents.Contains(x.ParentItemId))
                .OrderBy(x => x.PositionOrder).ThenBy(x => x.Id).ToListAsync(cancellationToken);
            foreach (var group in levelPositions.GroupBy(x => x.ParentItemId)) byParent[group.Key] = group.ToList();
            var childIds = levelPositions.Where(x => x.ChildItemId.HasValue).Select(x => x.ChildItemId!.Value)
                .Where(id => !itemMap.ContainsKey(id) && !processedParents.Contains(id)).Distinct().ToArray();
            if (childIds.Length == 0) { pendingParents = []; continue; }
            var childRows = await LoadItemRowsAsync(db, childIds, cancellationToken);
            foreach (var child in childRows) itemMap.TryAdd(child.Id, child);
            pendingParents = childRows.Select(x => x.Id).ToList();
        }
        var rootNodes = BuildChildren(rootItemId, byParent, itemMap, new HashSet<Guid>());

        await using var source = File.OpenRead(templatePath);
        await using var output = new MemoryStream();
        await source.CopyToAsync(output, cancellationToken);
        output.Position = 0;
        using (var word = WordprocessingDocument.Open(output, true))
        {
            var main = word.MainDocumentPart ?? throw new InvalidOperationException("В DOCX-шаблоне отсутствует основное содержимое.");
            var body = main.Document.Body ?? throw new InvalidOperationException("В DOCX-шаблоне отсутствует тело документа.");
            ExpandCollections(body, "Изделие", rootNodes);
            var rootTokens = RootTokens(root);
            ReplaceTokens(body, rootTokens);
            foreach (var header in main.HeaderParts) ReplaceTokens(header.Header, rootTokens);
            foreach (var footer in main.FooterParts) ReplaceTokens(footer.Footer, rootTokens);
            // Any remaining syntactically valid marker is unresolved and must not leak into the generated document.
            ClearUnresolvedMarkers(body);
            foreach (var header in main.HeaderParts) ClearUnresolvedMarkers(header.Header);
            foreach (var footer in main.FooterParts) ClearUnresolvedMarkers(footer.Footer);
            main.Document.Save();
        }
        return output.ToArray();
    }

    private static async Task<List<ItemRow>> LoadItemRowsAsync(PkiDbContext db, Guid[] ids, CancellationToken cancellationToken)
    {
        if (ids.Length == 0) return [];
        return await (from item in db.Items.AsNoTracking()
                      join model in db.ProductModels.AsNoTracking() on item.ProductModelId equals model.Id
                      join type in db.PkiTypes.AsNoTracking() on model.PkiTypeId equals type.Id
                      join project in db.Projects.AsNoTracking() on item.ProjectId equals project.Id
                      join manufacturer0 in db.Manufacturers.AsNoTracking() on model.ManufacturerId equals manufacturer0.Id into manufacturers
                      from manufacturer in manufacturers.DefaultIfEmpty()
                      join country0 in db.Countries.AsNoTracking() on model.CountryId equals country0.Id into countries
                      from country in countries.DefaultIfEmpty()
                      where ids.Contains(item.Id)
                      select new ItemRow(item.Id, item.ProjectId, item.Designation, item.SerialNumber, item.Note,
                          type.Name, model.Name, manufacturer == null ? "" : manufacturer.Name,
                          country == null ? "" : country.Name, project.Name, project.CreatedAt, project.Status,
                          project.ContractNumber ?? ""))
                     .ToListAsync(cancellationToken);
    }

    private static List<CompositionNode> BuildChildren(Guid parentId,
        IReadOnlyDictionary<Guid, List<CompositionPosition>> byParent,
        IReadOnlyDictionary<Guid, ItemRow> itemMap, HashSet<Guid> ancestry)
    {
        if (!byParent.TryGetValue(parentId, out var rows)) return [];
        if (!ancestry.Add(parentId)) return [];
        var result = new List<CompositionNode>(rows.Count);
        foreach (var position in rows)
        {
            ItemRow? child = position.ChildItemId is Guid childId && itemMap.TryGetValue(childId, out var found) ? found : null;
            var node = new CompositionNode(
                child?.Designation ?? position.DesignationSnapshot ?? "",
                child?.TypeName ?? position.TypeSnapshot ?? "",
                child?.ModelName ?? position.ModelSnapshot ?? "",
                child?.Manufacturer ?? position.ManufacturerSnapshot ?? "",
                child?.Country ?? position.CountrySnapshot ?? "",
                child?.SerialNumber ?? position.SerialSnapshot ?? "",
                position.Quantity,
                position.Note ?? "",
                position.ChildItemId,
                []);
            if (position.ChildItemId is Guid linkedId && itemMap.ContainsKey(linkedId))
                node = node with { Children = BuildChildren(linkedId, byParent, itemMap, new HashSet<Guid>(ancestry)) };
            result.Add(node);
        }
        return result;
    }

    private static Dictionary<string, string> RootTokens(ItemRow root) => new(StringComparer.Ordinal)
    {
        ["{{Изделие.Обозначение}}"] = root.Designation,
        ["{{Изделие.ТипПКИ}}"] = root.TypeName,
        ["{{Изделие.Модель}}"] = root.ModelName,
        ["{{Изделие.Производитель}}"] = root.Manufacturer,
        ["{{Изделие.Страна}}"] = root.Country,
        ["{{Изделие.СерийныйНомер}}"] = root.SerialNumber,
        ["{{Изделие.Примечание}}"] = root.Note ?? "",
        ["{{Проект.Наименование}}"] = root.ProjectName,
        ["{{Проект.ДатаСоздания}}"] = root.ProjectCreatedAt.ToLocalTime().ToString("dd.MM.yyyy"),
        ["{{Проект.Статус}}"] = root.ProjectStatus,
        ["{{Проект.НомерДоговора}}"] = root.ContractNumber
    };

    private static Dictionary<string, string> ElementTokens(CompositionNode node) => new(StringComparer.Ordinal)
    {
        ["{{Элемент.Обозначение}}"] = node.Designation,
        ["{{Элемент.ТипПКИ}}"] = node.TypeName,
        ["{{Элемент.Модель}}"] = node.Model,
        ["{{Элемент.Производитель}}"] = node.Manufacturer,
        ["{{Элемент.Страна}}"] = node.Country,
        ["{{Элемент.Количество}}"] = node.Quantity.ToString(),
        ["{{Элемент.СерийныйНомер}}"] = node.SerialNumber,
        ["{{Элемент.Примечание}}"] = node.Note
    };

    private static void ExpandCollections(OpenXmlElement scope, string owner, IReadOnlyList<CompositionNode> nodes)
    {
        while (true)
        {
            var templateRow = scope.Descendants<TableRow>()
                .FirstOrDefault(row => CollectionMarker.Matches(row.InnerText).Any(m => m.Groups["owner"].Value == owner));
            if (templateRow is null) break;
            var marker = CollectionMarker.Matches(templateRow.InnerText)
                .First(m => m.Groups["owner"].Value == owner);
            IReadOnlyList<CompositionNode> selected = ResolveCompositionPath(nodes, marker.Groups["path"].Value);
            // An immediately following row containing an Element.Sostav marker is treated as the
            // nested-composition continuation row for the current item. This lets the nested table
            // span the full width of the parent table while remaining visually attached to its item.
            var companionRow = templateRow.NextSibling<TableRow>();
            var hasCompanion = companionRow is not null &&
                CollectionMarker.Matches(companionRow.InnerText).Any(m => m.Groups["owner"].Value == "Элемент");
            OpenXmlElement? last = templateRow;
            foreach (var node in selected)
            {
                var clone = (TableRow)templateRow.CloneNode(true);
                var tokens = ElementTokens(node);
                tokens[marker.Value] = "";
                ReplaceTokensInRowOutsideNestedTables(clone, tokens);
                last!.InsertAfterSelf(clone);
                last = clone;
                if (hasCompanion && companionRow is not null)
                {
                    if (node.Children.Count > 0)
                    {
                        var nestedClone = (TableRow)companionRow.CloneNode(true);
                        ExpandCollections(nestedClone, "Элемент", node.Children);
                        last.InsertAfterSelf(nestedClone);
                        last = nestedClone;
                    }
                }
                else
                {
                    // Also support nested tables physically placed inside the repeating parent row.
                    ExpandCollections(clone, "Элемент", node.Children);
                }
            }
            templateRow.Remove();
            if (hasCompanion) companionRow!.Remove();
        }
    }

    // Each .Состав step traverses one level only. If the step has a type filter,
    // filtering is applied at that level; the final collection is flattened.
    private static IReadOnlyList<CompositionNode> ResolveCompositionPath(IReadOnlyList<CompositionNode> nodes, string path)
    {
        var steps = Regex.Matches(path, @"Состав(?:\[ТипПКИ=""(?<type>[^""]+)""\])?");
        IReadOnlyList<CompositionNode> current = nodes;
        foreach (Match step in steps)
        {
            var type = step.Groups["type"].Success ? step.Groups["type"].Value : null;
            var level = string.IsNullOrWhiteSpace(type) ? current : current
                .Where(n => string.Equals(n.TypeName, type, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (step.Index != steps[steps.Count - 1].Index) current = level.SelectMany(n => n.Children).ToArray();
            else current = level;
        }
        return current;
    }

    private static void ReplaceTokensInRowOutsideNestedTables(TableRow row, IReadOnlyDictionary<string, string> tokens)
    {
        foreach (var paragraph in row.Descendants<Paragraph>())
        {
            // The outer table is the first table ancestor. Text in nested tables belongs to the nested element context.
            if (paragraph.Ancestors<Table>().Count() > 1) continue;
            ReplaceTokensInParagraph(paragraph, tokens);
        }
    }

    private static void ReplaceTokens(OpenXmlElement element, IReadOnlyDictionary<string, string> tokens)
    {
        foreach (var paragraph in element.Descendants<Paragraph>()) ReplaceTokensInParagraph(paragraph, tokens);
    }

    // A Word marker can be split into several OpenXML runs by formatting. Replace across runs while
    // retaining the paragraph's existing runs and applying the replacement's formatting from its first run.
    private static void ReplaceTokensInParagraph(Paragraph paragraph, IReadOnlyDictionary<string, string> tokens)
    {
        if (tokens.Count == 0) return;
        var nodes = paragraph.Descendants<Text>().ToList();
        if (nodes.Count == 0) return;
        var starts = new int[nodes.Count];
        var ends = new int[nodes.Count];
        var builder = new System.Text.StringBuilder();
        for (var i = 0; i < nodes.Count; i++)
        {
            starts[i] = builder.Length;
            builder.Append(nodes[i].Text);
            ends[i] = builder.Length;
        }
        var combined = builder.ToString();
        if (combined.Length == 0) return;
        var alternatives = string.Join("|", tokens.Keys.OrderByDescending(x => x.Length).Select(Regex.Escape));
        var matches = Regex.Matches(combined, alternatives).Cast<Match>().ToList();
        foreach (var match in matches.AsEnumerable().Reverse())
        {
            var first = Enumerable.Range(0, nodes.Count).FirstOrDefault(i => match.Index >= starts[i] && match.Index < ends[i]);
            var last = Enumerable.Range(0, nodes.Count).FirstOrDefault(i => match.Index + match.Length > starts[i] && match.Index + match.Length <= ends[i]);
            var replacement = tokens[match.Value] ?? "";
            var localStart = match.Index - starts[first];
            var localEnd = match.Index + match.Length - starts[last];
            if (first == last)
            {
                SetText(nodes[first], nodes[first].Text[..localStart] + replacement + nodes[first].Text[localEnd..]);
            }
            else
            {
                SetText(nodes[first], nodes[first].Text[..localStart] + replacement);
                for (var i = first + 1; i < last; i++) SetText(nodes[i], "");
                SetText(nodes[last], nodes[last].Text[localEnd..]);
            }
        }
    }

    private static void SetText(Text text, string value)
    {
        text.Text = value;
        if (value.StartsWith(' ') || value.EndsWith(' ')) text.Space = SpaceProcessingModeValues.Preserve;
    }

    private static void ClearUnresolvedMarkers(OpenXmlElement element)
    {
        foreach (var paragraph in element.Descendants<Paragraph>())
        {
            var fullText = string.Concat(paragraph.Descendants<Text>().Select(x => x.Text));
            var unresolved = Regex.Matches(fullText, @"\{\{[^{}]+\}\}").Cast<Match>()
                .Select(x => x.Value).Distinct(StringComparer.Ordinal).ToDictionary(x => x, _ => "", StringComparer.Ordinal);
            if (unresolved.Count > 0) ReplaceTokensInParagraph(paragraph, unresolved);
        }
    }

    private sealed record ItemRow(Guid Id, Guid ProjectId, string Designation, string SerialNumber, string? Note,
        string TypeName, string ModelName, string Manufacturer, string Country, string ProjectName,
        DateTimeOffset ProjectCreatedAt, string ProjectStatus, string ContractNumber);

    private sealed record CompositionNode(string Designation, string TypeName, string Model, string Manufacturer,
        string Country, string SerialNumber, int Quantity, string Note, Guid? ChildItemId,
        IReadOnlyList<CompositionNode> Children);
}

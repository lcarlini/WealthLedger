using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using WealthLedger.Application.Repositories;
using WealthLedger.Application.Services;
using WealthLedger.Contracts.Domain;
using WealthLedger.Contracts.Domain.Enums;
using Microsoft.Extensions.Logging;

namespace WealthLedger.Infrastructure.Services;

public class OfxImportService : IOfxImportService
{
    private readonly IRepository<StatementImport> _importRepository;
    private readonly IRepository<BankTransaction> _transactionRepository;
    private readonly ILogger<OfxImportService> _logger;
    private readonly IUnitOfWork _unitOfWork;

    private static readonly Regex InstallmentRegex =
        new(@"[Pp]arcela\s+(\d+)\s*/\s*(\d+)", RegexOptions.Compiled);

    public OfxImportService(
        IRepository<StatementImport> importRepository,
        IRepository<BankTransaction> transactionRepository,
        ILogger<OfxImportService> logger,
        IUnitOfWork unitOfWork)
    {
        _importRepository = importRepository;
        _transactionRepository = transactionRepository;
        _logger = logger;
        _unitOfWork = unitOfWork;
    }

    public async Task<StatementImport> ImportOfxAsync(Stream fileContent, string fileName, StatementSource source)
    {
        // Parse before touching the database: a malformed file must never remove an existing import.
        var transactions = ParseOfx(fileContent);
        if (transactions.Count == 0)
            throw new InvalidOperationException("The OFX file has no readable transactions; the existing import was left untouched.");

        StatementImport? result = null;
        await _unitOfWork.ExecuteAsync(async () =>
        {
            result = await SaveImportAsync(transactions, fileName, source);
        });
        return result!;
    }

    internal static string DedupeKey(string? fitId, DateTime date, decimal amount, string? description) =>
        string.IsNullOrWhiteSpace(fitId)
            ? string.Create(CultureInfo.InvariantCulture, $"d|{date:yyyy-MM-dd}|{amount:F2}|{(description ?? "").Trim().ToUpperInvariant()}")
            : string.Create(CultureInfo.InvariantCulture, $"f|{fitId.Trim()}|{date:yyyy-MM-dd}|{amount:F2}");

    private async Task<StatementImport> SaveImportAsync(List<ParsedTransaction> transactions, string fileName, StatementSource source)
    {
        var now = DateTime.UtcNow;

        // Duplicate prevention: if same filename already imported, remove old data and update
        var existingImports = await _importRepository.GetAllAsync();
        var existing = existingImports.FirstOrDefault(i =>
            string.Equals(i.FileName, fileName, StringComparison.OrdinalIgnoreCase));

        // The same statement saved under another name (or an overlapping period) must not double the spending.
        // Compare against transactions from *other* imports only: two identical rows inside one file are real.
        var knownKeys = (await _transactionRepository.GetAllAsync())
            .Where(t => existing == null || t.StatementImportId != existing.Id)
            .Select(t => DedupeKey(t.FitId, t.Date, t.Amount, t.Description))
            .ToHashSet();
        transactions = transactions
            .Where(t => !knownKeys.Contains(DedupeKey(t.FitId, t.Date, t.Amount, t.Description)))
            .ToList();

        if (existing != null)
        {
            // Delete old transactions belonging to this import
            var oldTransactions = (await _transactionRepository.GetAllAsync())
                .Where(t => t.StatementImportId == existing.Id)
                .ToList();
            foreach (var old in oldTransactions)
                await _transactionRepository.DeleteAsync(old.Id);

            existing.Source = source;
            existing.TransactionCount = transactions.Count;
            existing.UpdatedDate = now;
            existing = await _importRepository.UpsertAsync(existing);

            foreach (var t in transactions)
            {
                var tx = new BankTransaction
                {
                    StatementImportId = existing.Id,
                    FitId = t.FitId,
                    TransactionType = t.TransactionType,
                    Date = t.Date,
                    Amount = t.Amount,
                    Description = t.Description,
                    Category = t.Category,
                    InstallmentNumber = t.InstallmentNumber,
                    InstallmentTotal = t.InstallmentTotal,
                    CreatedDate = now,
                    UpdatedDate = now
                };
                await _transactionRepository.UpsertAsync(tx);
            }

            return existing;
        }

        // New import
        var importEntity = new StatementImport
        {
            FileName = fileName,
            Source = source,
            TransactionCount = transactions.Count,
            CreatedDate = now,
            UpdatedDate = now
        };
        importEntity = await _importRepository.UpsertAsync(importEntity);

        foreach (var t in transactions)
        {
            var tx = new BankTransaction
            {
                StatementImportId = importEntity.Id,
                FitId = t.FitId,
                TransactionType = t.TransactionType,
                Date = t.Date,
                Amount = t.Amount,
                Description = t.Description,
                Category = t.Category,
                InstallmentNumber = t.InstallmentNumber,
                InstallmentTotal = t.InstallmentTotal,
                CreatedDate = now,
                UpdatedDate = now
            };
            await _transactionRepository.UpsertAsync(tx);
        }

        return importEntity;
    }

    public async Task<IEnumerable<StatementImport>> GetImportsAsync()
    {
        return await _importRepository.GetAllAsync();
    }

    public async Task<IEnumerable<BankTransaction>> GetTransactionsByImportIdAsync(Guid importId)
    {
        var all = await _transactionRepository.GetAllAsync();
        return all.Where(t => t.StatementImportId == importId).OrderBy(t => t.Date);
    }

    public async Task<bool> DeleteImportAsync(Guid importId)
    {
        var import = await _importRepository.GetAsync(importId);
        if (import == null) return false;

        await _unitOfWork.ExecuteAsync(async () =>
        {
            var transactions = (await _transactionRepository.GetAllAsync())
                .Where(t => t.StatementImportId == importId)
                .ToList();
            foreach (var tx in transactions)
                await _transactionRepository.DeleteAsync(tx.Id);

            await _importRepository.DeleteAsync(importId);
        });
        return true;
    }

    // ────────────────────────────────────────────────────────────────
    //  OFX SGML + XML parser
    // ────────────────────────────────────────────────────────────────

    private record ParsedTransaction(
        string? FitId,
        string TransactionType,
        DateTime Date,
        decimal Amount,
        string Description,
        int? InstallmentNumber,
        int? InstallmentTotal,
        string? Category);

    private List<ParsedTransaction> ParseOfx(Stream stream)
    {
        try
        {
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            var bytes = buffer.ToArray();
            // Many Brazilian banks declare CHARSET:1252 (or ENCODING:USASCII) and send Windows-1252/Latin-1 bytes.
            var head = Encoding.ASCII.GetString(bytes, 0, Math.Min(bytes.Length, 600));
            var legacy = Regex.IsMatch(head, @"CHARSET\s*:\s*(1252|ISO-8859-1|LATIN1)", RegexOptions.IgnoreCase);
            var encoding = legacy ? Encoding.Latin1 : Encoding.UTF8;
            using var reader = new StreamReader(new MemoryStream(bytes), encoding, detectEncodingFromByteOrderMarks: true);
            var raw = reader.ReadToEnd();

            var xmlContent = ExtractXmlFromOfx(raw);
            if (string.IsNullOrWhiteSpace(xmlContent))
            {
                _logger.LogWarning("OFX file contains no XML/SGML content after header stripping");
                return [];
            }

            var doc = XDocument.Parse(xmlContent);
            var stmtTrns = doc.Descendants()
                .Where(e => e.Name.LocalName == "STMTTRN")
                .ToList();

            var list = new List<ParsedTransaction>();

            foreach (var stmt in stmtTrns)
            {
                var fitId = GetValue(stmt, "FITID");
                var trnType = GetValue(stmt, "TRNTYPE") ?? "OTHER";
                var dtStr = GetValue(stmt, "DTPOSTED");
                var amtStr = GetValue(stmt, "TRNAMT");
                var memo = GetValue(stmt, "MEMO");
                var name = GetValue(stmt, "NAME");

                var desc = string.IsNullOrEmpty(memo)
                    ? (name ?? "")
                    : (string.IsNullOrEmpty(name) ? memo : $"{name} - {memo}");

                if (string.IsNullOrEmpty(dtStr) || string.IsNullOrEmpty(amtStr))
                    continue;

                if (!DateTime.TryParseExact(
                        dtStr.AsSpan(0, Math.Min(8, dtStr.Length)),
                        "yyyyMMdd", CultureInfo.InvariantCulture,
                        DateTimeStyles.None, out var dt))
                    continue;

                if (!decimal.TryParse(
                        amtStr.Replace(",", "."),
                        NumberStyles.Any,
                        CultureInfo.InvariantCulture,
                        out var amt))
                    continue;

                // Extract installment info from description (e.g. "Parcela 2/10")
                int? installNum = null, installTotal = null;
                var installMatch = InstallmentRegex.Match(desc);
                if (installMatch.Success)
                {
                    installNum = int.Parse(installMatch.Groups[1].Value);
                    installTotal = int.Parse(installMatch.Groups[2].Value);
                }

                var category = CategorizeTransaction(desc);
                list.Add(new ParsedTransaction(
                    fitId, trnType.Trim().ToUpperInvariant(), dt, amt,
                    desc.Trim(), installNum, installTotal, category));
            }

            _logger.LogInformation("Parsed {Count} transactions from OFX", list.Count);
            return list;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to parse OFX file");
            throw new InvalidOperationException("The OFX file could not be parsed; the existing import was left untouched.", ex);
        }
    }

    /// <summary>
    /// Strips the OFX SGML header and converts SGML tags to well-formed XML
    /// so that XDocument.Parse can handle it.
    /// </summary>
    private static string ExtractXmlFromOfx(string raw)
    {
        // Find the start of the OFX XML/SGML body
        var ofxIndex = raw.IndexOf("<OFX>", StringComparison.OrdinalIgnoreCase);
        if (ofxIndex < 0) return string.Empty;

        var sgml = raw[ofxIndex..];

        // OFX SGML uses tags that may not be properly closed.
        // Strategy: ensure all leaf-level tags are self-closed.
        // We process line by line and close any unclosed tags.
        sgml = CloseOpenSgmlTags(sgml);
        sgml = EscapeInvalidXmlAmpersands(sgml);

        // Wrap in XML declaration so parser is happy
        return $"<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n{sgml}";
    }

    /// <summary>
    /// Some OFX exports include raw '&' in MEMO/NAME values (e.g. "A & B"),
    /// which is invalid XML and makes XDocument.Parse fail.
    /// Escapes only ampersands that are not already valid XML entities.
    /// </summary>
    private static string EscapeInvalidXmlAmpersands(string content)
    {
        return Regex.Replace(
            content,
            @"&(?!amp;|lt;|gt;|quot;|apos;|#\d+;|#x[0-9a-fA-F]+;)",
            "&amp;");
    }

    /// <summary>
    /// In OFX SGML, leaf elements are written as &lt;TAG&gt;value without a closing tag.
    /// This method adds closing tags where missing.
    /// </summary>
    private static string CloseOpenSgmlTags(string sgml)
    {
        var sb = new StringBuilder(sgml.Length + 1024);
        var lines = sgml.Split('\n');

        // Known OFX container tags that should NOT be self-closed
        var containerTags = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "OFX", "SIGNONMSGSRSV1", "SONRS", "STATUS", "FI",
            "BANKMSGSRSV1", "STMTTRNRS", "STMTRS", "BANKACCTFROM", "BANKTRANLIST",
            "STMTTRN", "LEDGERBAL", "BALLIST", "BAL", "AVAILBAL",
            "CREDITCARDMSGSRSV1", "CCSTMTTRNRS", "CCSTMTRS", "CCACCTFROM",
            "INVSTMTMSGSRSV1", "INVSTMTTRNRS", "INVSTMTRS"
        };

        foreach (var rawLine in lines)
        {
            var line = rawLine.Trim();
            if (string.IsNullOrEmpty(line))
            {
                sb.AppendLine();
                continue;
            }

            // Check if line is: <TAG>value  (opening tag with value, no closing tag)
            var match = Regex.Match(line, @"^<([A-Za-z0-9_.]+)>(.+)$");
            if (match.Success)
            {
                var tag = match.Groups[1].Value;
                var value = match.Groups[2].Value.Trim();

                // If value doesn't start with '<' it's a leaf value
                // But skip if it already ends with a closing tag (well-formed XML)
                if (!value.StartsWith('<') && !containerTags.Contains(tag))
                {
                    if (value.EndsWith($"</{tag}>", StringComparison.OrdinalIgnoreCase))
                    {
                        sb.AppendLine(line);
                    }
                    else
                    {
                        sb.AppendLine($"<{tag}>{value}</{tag}>");
                    }
                    continue;
                }
            }

            sb.AppendLine(line);
        }

        return sb.ToString();
    }

    // ────────────────────────────────────────────────────────────────
    //  Auto-categorization
    // ────────────────────────────────────────────────────────────────

    private static readonly (string keyword, string category)[] CategoryRules =
    [
        // Transport
        ("UBER", "Transport"),
        ("99POP", "Transport"),
        ("99 POP", "Transport"),
        ("CABIFY", "Transport"),
        ("POSTO", "Fuel"),
        ("SHELL", "Fuel"),
        ("IPIRANGA", "Fuel"),
        ("ESTACIONAMENTO", "Transport"),
        ("PARKING", "Transport"),

        // Food & Delivery
        ("IFOOD", "Food"),
        ("RAPPI", "Food"),
        ("RESTAURANTE", "Food"),
        ("REST ", "Food"),
        ("LANCHONETE", "Food"),
        ("PADARIA", "Food"),
        ("CAFE", "Food"),
        ("STARBUCKS", "Food"),
        ("MCDONALDS", "Food"),
        ("BURGER", "Food"),
        ("PIZZA", "Food"),
        ("SUSHI", "Food"),
        ("BAR ", "Food"),
        ("MERCADO", "Groceries"),
        ("SUPERMERCADO", "Groceries"),
        ("CARREFOUR", "Groceries"),
        ("PAO DE ACUCAR", "Groceries"),
        ("EXTRA HIPER", "Groceries"),
        ("ATACADAO", "Groceries"),
        ("ASSAI", "Groceries"),

        // Subscriptions
        ("NETFLIX", "Subscriptions"),
        ("SPOTIFY", "Subscriptions"),
        ("AMAZON PRIME", "Subscriptions"),
        ("DISNEY", "Subscriptions"),
        ("HBO", "Subscriptions"),
        ("APPLE.COM", "Subscriptions"),
        ("GOOGLE ", "Subscriptions"),
        ("YOUTUBE", "Subscriptions"),
        ("STEAM", "Subscriptions"),

        // Health
        ("FARMACIA", "Health"),
        ("DROGARIA", "Health"),
        ("DROGA", "Health"),
        ("HOSPITAL", "Health"),
        ("CLINICA", "Health"),
        ("MEDICO", "Health"),
        ("DENTISTA", "Health"),
        ("ACADEMIA", "Health"),
        ("SMART FIT", "Health"),

        // Shopping
        ("AMAZON", "Shopping"),
        ("MERCADOLIVRE", "Shopping"),
        ("AMERICANAS", "Shopping"),
        ("MAGAZINE", "Shopping"),
        ("SHOPEE", "Shopping"),
        ("ALIEXPRESS", "Shopping"),
        ("SHEIN", "Shopping"),

        // Utilities
        ("LIGHT", "Utilities"),
        ("ENEL", "Utilities"),
        ("COPEL", "Utilities"),
        ("SABESP", "Utilities"),
        ("CEDAE", "Utilities"),
        ("VIVO", "Telecom"),
        ("CLARO", "Telecom"),
        ("TIM", "Telecom"),
        ("OI ", "Telecom"),
        ("NET ", "Telecom"),

        // Housing
        ("ALUGUEL", "Housing"),
        ("CONDOMINIO", "Housing"),
        ("IPTU", "Housing"),

        // Education
        ("ESCOLA", "Education"),
        ("FACULDADE", "Education"),
        ("UNIVERSIDADE", "Education"),
        ("CURSO", "Education"),
        ("UDEMY", "Education"),
        ("COURSERA", "Education"),

        // Transfer/PIX
        ("PIX", "Transfer"),
        ("TRANSFER", "Transfer"),
        ("TED", "Transfer"),
        ("DOC", "Transfer"),

        // Fees
        ("TARIFA", "Fees"),
        ("IOF", "Fees"),
        ("ANUIDADE", "Fees"),
        ("JUROS", "Fees"),
    ];

    /// <summary>Every category the keyword rules can assign, plus the fallback.</summary>
    public static IEnumerable<string> KnownCategories =>
        CategoryRules.Select(r => r.category).Append("Other").Distinct(StringComparer.OrdinalIgnoreCase);

    public static string? CategorizeTransaction(string description)
    {
        if (string.IsNullOrWhiteSpace(description)) return null;
        var upper = description.ToUpperInvariant();
        // The most specific (longest) keyword wins, so "MERCADOLIVRE" beats "MERCADO".
        string? best = null;
        var bestLength = 0;
        foreach (var (keyword, category) in CategoryRules)
        {
            var trimmed = keyword.Trim();
            if (trimmed.Length <= bestLength) continue;
            if (!ContainsKeyword(upper, keyword)) continue;
            best = category;
            bestLength = trimmed.Length;
        }
        return best ?? "Other";
    }

    // Very short keywords (TED, TIM, DOC, IOF...) must match whole words, not fragments of other words.
    private static bool ContainsKeyword(string upper, string keyword)
    {
        var trimmed = keyword.Trim();
        if (trimmed.Length > 4)
            return upper.Contains(keyword, StringComparison.Ordinal);
        var index = 0;
        while ((index = upper.IndexOf(trimmed, index, StringComparison.Ordinal)) >= 0)
        {
            var before = index == 0 || !char.IsLetter(upper[index - 1]);
            var end = index + trimmed.Length;
            var after = end >= upper.Length || !char.IsLetter(upper[end]);
            if (before && after) return true;
            index++;
        }
        return false;
    }

    /// <summary>
    /// Re-categorizes all existing bank transactions that have no category or have "Other".
    /// </summary>
    public async Task<int> RecategorizeAllAsync()
    {
        var all = (await _transactionRepository.GetAllAsync()).ToList();
        int updated = 0;
        foreach (var tx in all)
        {
            // Respect categories already set (possibly by hand): only fill empty or generic ones.
            if (!string.IsNullOrWhiteSpace(tx.Category) && tx.Category != "Other")
                continue;
            var newCat = CategorizeTransaction(tx.Description);
            if (tx.Category != newCat)
            {
                tx.Category = newCat;
                tx.UpdatedDate = DateTime.UtcNow;
                await _transactionRepository.UpsertAsync(tx);
                updated++;
            }
        }
        return updated;
    }

    private static string? GetValue(XElement parent, string localName)
    {
        return parent.Elements()
            .FirstOrDefault(e => e.Name.LocalName == localName)?
            .Value;
    }
}

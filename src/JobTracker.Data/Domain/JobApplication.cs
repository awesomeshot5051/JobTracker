namespace JobTracker.Data.Domain;

public class JobApplication : IEncryptedEntity, IPackedEntity
{
    private decimal? _payMin;
    private decimal? _payMax;

    public Guid Id { get; set; } = Guid.NewGuid();

    public string UserId { get; set; } = "";

    public string Company { get; set; } = "";

    public string JobTitle { get; set; } = "";

    public string? PostingUrl { get; set; }

    /// <summary>Where it was found or applied: LinkedIn, Indeed, company site, referral, and so on.</summary>
    public string? Source { get; set; }

    /// <summary>City, region, or "Remote". Separate from <see cref="Source"/>.</summary>
    public string? Location { get; set; }

    public EmploymentType EmploymentType { get; set; } = EmploymentType.FullTime;

    public WorkArrangement WorkArrangement { get; set; } = WorkArrangement.OnSite;

    /// <summary>
    /// Pay amounts are stored encrypted inside <see cref="PayData"/>, so these two properties are not columns. Setting
    /// either one updates <see cref="PayData"/>.
    /// </summary>
    public decimal? PayMin
    {
        get => _payMin;
        set
        {
            _payMin = value;
            Repack();
        }
    }

    public decimal? PayMax
    {
        get => _payMax;
        set
        {
            _payMax = value;
            Repack();
        }
    }

    /// <summary>The encrypted "Pay" column: "min;max" in invariant format. Null when no pay is recorded.</summary>
    public string? PayData { get; set; }

    /// <summary>
    /// The old plain-text pay columns from before encryption was added. They stay NULL for every row of an account
    /// that has a vault; the vault setup moves any values left in them into <see cref="PayData"/> and clears them.
    /// </summary>
    public decimal? LegacyPayMin { get; set; }

    public decimal? LegacyPayMax { get; set; }

    public PayPeriod? PayPeriod { get; set; }

    /// <summary>ISO 4217 code such as USD.</summary>
    public string? PayCurrency { get; set; }

    public ApplicationStatus Status { get; set; } = ApplicationStatus.Saved;

    public DateOnly? DateApplied { get; set; }

    public DateOnly? FollowUpDate { get; set; }

    public string? Notes { get; set; }

    /// <summary>
    /// Values of the user's custom fields as a JSON object of definition id to text value, or null when none are set.
    /// Parse and write it through the application layer's CustomFieldValues helper, which validates it.
    /// </summary>
    public string? CustomFieldsJson { get; set; }

    /// <summary>All timestamps are UTC.</summary>
    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    public DateTimeOffset StatusChangedAt { get; set; }

    public List<Contact> Contacts { get; set; } = [];

    public List<Interaction> Interactions { get; set; } = [];

    /// <summary>Fills <see cref="PayMin"/> and <see cref="PayMax"/> from the decrypted <see cref="PayData"/>.</summary>
    public void Unpack()
    {
        _payMin = null;
        _payMax = null;
        if (string.IsNullOrEmpty(PayData))
        {
            return;
        }

        var parts = PayData.Split(';');
        if (parts.Length == 2)
        {
            _payMin = ParseAmount(parts[0]);
            _payMax = ParseAmount(parts[1]);
        }
    }

    private void Repack() =>
        PayData = _payMin is null && _payMax is null
            ? null
            : string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{_payMin};{_payMax}");

    private static decimal? ParseAmount(string text) =>
        decimal.TryParse(text, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var value) ? value : null;
}

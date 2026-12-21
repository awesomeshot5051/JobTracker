using JobTracker.Application.Applications;
using JobTracker.Application.Csv;
using JobTracker.Data.Domain;

namespace JobTracker.Tests;

public sealed class CsvTests
{
    [Fact]
    public void Writer_and_parser_round_trip_awkward_values()
    {
        var rows = new List<IReadOnlyList<string?>>
        {
            new List<string?> { "plain", "with,comma", "with \"quotes\"", "line one\nline two", "  padded  ", "unicode é 日本 🙂", "" },
            new List<string?> { null, "a", "b", "c\r\nd", "", " ", "end" },
        };

        var parsed = CsvFormat.Parse(CsvFormat.Write(rows));

        Assert.Equal(2, parsed.Count);
        Assert.Equal(["plain", "with,comma", "with \"quotes\"", "line one\nline two", "  padded  ", "unicode é 日本 🙂", ""], parsed[0]);
        Assert.Equal(["", "a", "b", "c\r\nd", "", " ", "end"], parsed[1]);
    }

    [Theory]
    [InlineData("=SUM(A1:A9)")]
    [InlineData("+1+1")]
    [InlineData("-2+3")]
    [InlineData("@cmd")]
    [InlineData("\tTabbed")]
    [InlineData("-bullet point")]
    public void Cells_that_could_run_as_formulas_are_neutralised_and_restored(string value)
    {
        var csv = CsvFormat.Write([[value]]);
        Assert.StartsWith("'", csv, StringComparison.Ordinal);

        var cell = CsvFormat.Parse(csv)[0][0];
        Assert.StartsWith("'", cell, StringComparison.Ordinal);
        Assert.Equal(value, CsvFormat.Unprotect(cell));
    }

    [Theory]
    [InlineData("'@home")]
    [InlineData("''=double")]
    [InlineData("'-5 degrees")]
    [InlineData("'=")]
    public void Text_that_already_starts_with_an_apostrophe_and_a_trigger_round_trips_exactly(string value)
    {
        var cell = CsvFormat.Parse(CsvFormat.Write([[value]]))[0][0];
        Assert.Equal(value, CsvFormat.Unprotect(cell));
    }

    [Theory]
    [InlineData("'quoted text")]
    [InlineData("it's fine")]
    [InlineData("'")]
    public void Ordinary_apostrophes_are_left_alone(string value) => Assert.Equal(value, CsvFormat.Unprotect(value));

    [Fact]
    public void Parser_accepts_all_line_endings_a_bom_and_a_missing_final_newline()
    {
        Assert.Equal(3, CsvFormat.Parse("\uFEFFa,b\r\nc,d\ne,f").Count);
        Assert.Equal(2, CsvFormat.Parse("a,b\rc,d\r").Count);
        Assert.Equal([["a", "", "c"]], CsvFormat.Parse("a,,c"));
        Assert.Empty(CsvFormat.Parse(""));
    }

    [Theory]
    [InlineData("a,\"unterminated")]
    [InlineData("a,b\"c,d")]
    public void Parser_rejects_broken_quoting(string text) => Assert.Throws<CsvFormatException>(() => CsvFormat.Parse(text));

    [Fact]
    public void Export_then_import_returns_the_same_applications()
    {
        var original = new JobApplication
        {
            Company = "=HYPERLINK(\"http://evil\")",
            JobTitle = "Engineer, Staff",
            PostingUrl = "https://jobs.example.com/1?a=1&b=2",
            Source = "Referral",
            Location = "Zürich",
            EmploymentType = EmploymentType.PartTime,
            WorkArrangement = WorkArrangement.Hybrid,
            PayMin = 55.5m,
            PayMax = 70m,
            PayPeriod = PayPeriod.Hourly,
            PayCurrency = "EUR",
            Status = ApplicationStatus.Interviewing,
            DateApplied = new DateOnly(2026, 3, 14),
            FollowUpDate = new DateOnly(2026, 4, 1),
            Notes = "- first bullet\n- second \"quoted\" bullet, with a comma",
        };

        var csv = ApplicationCsv.Export([original], []);
        var result = ApplicationCsv.Parse(csv, []);

        Assert.Empty(result.Errors);
        var row = Assert.Single(result.Rows);
        var input = row.Input;
        Assert.Equal(original.Company, input.Company);
        Assert.Equal(original.JobTitle, input.JobTitle);
        Assert.Equal(original.PostingUrl, input.PostingUrl);
        Assert.Equal("Zürich", input.Location);
        Assert.Equal(EmploymentType.PartTime, input.EmploymentType);
        Assert.Equal(WorkArrangement.Hybrid, input.WorkArrangement);
        Assert.Equal(55.5m, input.PayMin);
        Assert.Equal(70m, input.PayMax);
        Assert.Equal(PayPeriod.Hourly, input.PayPeriod);
        Assert.Equal("EUR", input.PayCurrency);
        Assert.Equal(ApplicationStatus.Interviewing, input.Status);
        Assert.Equal(new DateOnly(2026, 3, 14), input.DateApplied);
        Assert.Equal(new DateOnly(2026, 4, 1), input.FollowUpDate);
        Assert.Equal(original.Notes, input.Notes);
    }

    [Fact]
    public void A_custom_field_whose_name_starts_with_a_formula_character_survives_a_round_trip()
    {
        var field = new CustomFieldDefinition { Id = Guid.NewGuid(), Name = "+1 referral", Type = CustomFieldType.Text, UserId = "u" };
        var app = new JobApplication { Company = "C", JobTitle = "T", CustomFieldsJson = JobTracker.Application.CustomFields.CustomFieldValues.Serialize(new Dictionary<Guid, string> { [field.Id] = "Pat" }) };

        var csv = ApplicationCsv.Export([app], [field]);
        var result = ApplicationCsv.Parse(csv, [field]);

        Assert.Empty(result.Errors);
        Assert.Empty(result.IgnoredColumns);
        Assert.Equal("Pat", result.Rows[0].Input.CustomFields[field.Id]);
    }

    [Fact]
    public void The_template_is_itself_a_valid_import_file()
    {
        var result = ApplicationCsv.Parse(ApplicationCsv.Template([]), []);
        Assert.Empty(result.Errors);
        Assert.Equal("Example Corp", Assert.Single(result.Rows).Input.Company);
    }

    [Fact]
    public void Friendly_headers_values_and_dates_are_understood()
    {
        const string csv = "Employer,Position,URL,Type,Arrangement,Min pay,Max pay,Pay Period,Applied,Follow Up,Status\r\n" +
                           "Acme,Dev,https://a.test,Full-time,On-site,\"$90,000\",\"$120,000.50\",per year,3/14/2026,2026-03-28,applied\r\n" +
                           "Beta,Ops,,part time,in office,,,Hourly,,,GHOSTED\r\n";

        var result = ApplicationCsv.Parse(csv, []);

        Assert.Empty(result.Errors);
        Assert.Equal(2, result.Rows.Count);
        var first = result.Rows[0].Input;
        Assert.Equal(EmploymentType.FullTime, first.EmploymentType);
        Assert.Equal(WorkArrangement.OnSite, first.WorkArrangement);
        Assert.Equal(90000m, first.PayMin);
        Assert.Equal(120000.50m, first.PayMax);
        Assert.Equal(PayPeriod.Yearly, first.PayPeriod);
        Assert.Equal(new DateOnly(2026, 3, 14), first.DateApplied);
        Assert.Equal(ApplicationStatus.Applied, first.Status);
        Assert.Equal(EmploymentType.PartTime, result.Rows[1].Input.EmploymentType);
        Assert.Equal(ApplicationStatus.Ghosted, result.Rows[1].Input.Status);
    }

    [Fact]
    public void Problems_are_reported_with_row_numbers_and_nothing_is_accepted()
    {
        const string csv = "Company,Job title,Status,Date applied,Pay from,Posting URL\r\n" +
                           "Good,Dev,Applied,2026-01-01,,\r\n" +
                           ",NoCompany,Applied,,,\r\n" +
                           "Bad,Status,Nope,,,\r\n" +
                           "Bad,Date,Applied,yesterday,,\r\n" +
                           "Bad,Pay,Applied,,lots,\r\n" +
                           "Bad,Url,Applied,,,javascript:alert(1)\r\n";

        var result = ApplicationCsv.Parse(csv, []);

        Assert.Contains(result.Errors, e => e.StartsWith("Row 3:", StringComparison.Ordinal));
        Assert.Contains(result.Errors, e => e.StartsWith("Row 4:", StringComparison.Ordinal) && e.Contains("Status", StringComparison.Ordinal));
        Assert.Contains(result.Errors, e => e.StartsWith("Row 5:", StringComparison.Ordinal) && e.Contains("date", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(result.Errors, e => e.StartsWith("Row 6:", StringComparison.Ordinal) && e.Contains("number", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(result.Errors, e => e.StartsWith("Row 7:", StringComparison.Ordinal) && e.Contains("http", StringComparison.Ordinal));
        Assert.DoesNotContain(result.Errors, e => e.StartsWith("Row 2:", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("")]
    [InlineData("Company,Job title\r\n")]
    [InlineData("Name,Value\r\na,b\r\n")]
    [InlineData("Company,Company,Job title\r\na,b,c\r\n")]
    [InlineData("Company,Job title\r\n\"unterminated,x\r\n")]
    public void Unusable_files_are_rejected_clearly(string csv)
    {
        var result = ApplicationCsv.Parse(csv, []);
        Assert.NotEmpty(result.Errors);
        Assert.Empty(result.Rows);
    }

    [Fact]
    public void Unknown_columns_are_skipped_and_blank_rows_ignored()
    {
        var result = ApplicationCsv.Parse("Company,Job title,Favourite colour\r\nA,B,blue\r\n,,\r\n\r\nC,D,red\r\n", []);
        Assert.Empty(result.Errors);
        Assert.Equal(2, result.Rows.Count);
        Assert.Equal(["Favourite colour"], result.IgnoredColumns);
    }

    [Fact]
    public void Files_with_too_many_rows_are_refused()
    {
        var csv = "Company,Job title\r\n" + string.Concat(Enumerable.Range(0, ApplicationCsv.MaxRows + 1).Select(i => $"C{i},T\r\n"));
        var result = ApplicationCsv.Parse(csv, []);
        Assert.Contains(result.Errors, e => e.Contains("more than", StringComparison.Ordinal));
        Assert.Empty(result.Rows);
    }

    [Theory]
    [InlineData("Company")]
    [InlineData("job title")]
    [InlineData("Pay-From")]
    [InlineData("Follow up")]
    [InlineData("URL")]
    public void Built_in_column_names_are_reserved_for_custom_fields(string name) => Assert.True(ApplicationCsv.IsReservedHeader(name));

    [Fact]
    public void Other_names_are_free_for_custom_fields() => Assert.False(ApplicationCsv.IsReservedHeader("Visa sponsorship"));
}

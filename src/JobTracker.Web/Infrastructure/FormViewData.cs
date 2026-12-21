using JobTracker.Data.Domain;
using Microsoft.AspNetCore.Mvc.ViewFeatures;

namespace JobTracker.Web.Infrastructure;

public static class FormViewData
{
    /// <summary>View data for the shared application form: the field-name prefix and the user's custom field definitions.</summary>
    public static ViewDataDictionary For(ViewDataDictionary parent, IReadOnlyList<CustomFieldDefinition> definitions)
    {
        ArgumentNullException.ThrowIfNull(parent);
        var data = new ViewDataDictionary(parent);
        data.TemplateInfo.HtmlFieldPrefix = "Input";
        data["CustomFieldDefinitions"] = definitions;
        return data;
    }
}

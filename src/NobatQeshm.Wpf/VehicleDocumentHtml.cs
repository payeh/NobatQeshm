using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace NobatQeshm.Wpf;

internal static class VehicleDocumentHtml
{
    private const string ResourcePrefix = "NobatQeshm.VehicleDocuments.";
    private static readonly Regex Placeholder = new(@"{{([a-z_]+)}}", RegexOptions.CultureInvariant);
    private static readonly Lazy<string> Page = new(() => ReadText("PrintPage.html"));
    private static readonly Lazy<string> Traffic = new(() => ReadText("TrafficPermit.html"));
    private static readonly Lazy<string> Commitment = new(() => ReadText("Commitment.html"));
    private static readonly Lazy<string> Logo = new(() => DataImage("logo_with_text.png"));
    private static readonly Lazy<string> Police = new(() => DataImage("logo_rahvar.png"));
    private static readonly Lazy<string> Font = new(() => Base64("Estedad-Light.woff2"));
    private static readonly Lazy<string> FontLicense = new(() => WebUtility.HtmlEncode(ReadText("Estedad-OFL.txt")));

    internal static string Title(VehicleDocumentKind kind) =>
        kind == VehicleDocumentKind.TrafficPermit ? "پروانه تردد خودرو" : "تعهد نامه";

    internal static string Plate(JsonObject? vehicle) => string.Join(" - ",
        new[] { vehicle.Text("plkNumber"), vehicle.Text("plkSeriesNumber") }.Where(value => value.Length > 0));

    internal static string Build(VehicleDocumentKind kind, JsonObject data)
    {
        var vehicle = data.Object("vehicleInfo");
        var owner = data.Object("ownerInfo");
        var letter = data.Object("letterInfo");
        var values = new Dictionary<string, string>
        {
            ["qeshm_logo"] = Logo.Value,
            ["police_logo"] = Police.Value,
            ["serial"] = Safe(PersianDigits(letter.Text("serialNumber"))),
            ["date"] = Safe(PersianDigits(letter.Text("createdDate"))),
            ["owner_name"] = Safe(owner.Text("fullName")),
            ["national_code"] = Safe(PersianDigits(owner.Text("melliCode"))),
            ["phone"] = Safe(PersianDigits(owner.Text("phone"))),
            ["address"] = Safe(owner.Text("address")),
            ["vehicle"] = Safe(vehicle.Text("type")),
            ["plate"] = Safe(PersianDigits(Plate(vehicle))),
            ["system_type"] = Safe(vehicle.Text("systemType")),
            ["engine"] = Safe(vehicle.Text("engineNumber")),
            ["chassis"] = Safe(vehicle.Text("chassisNumber")),
            ["model"] = Safe(vehicle.Text("model")),
            ["valid_until"] = Safe(data.Text(kind == VehicleDocumentKind.TrafficPermit ? "validity" : "deadline"))
        };
        var content = Fill(kind == VehicleDocumentKind.TrafficPermit ? Traffic.Value : Commitment.Value, values);
        return Fill(Page.Value, new Dictionary<string, string>
        {
            ["title"] = Safe(Title(kind)),
            ["font"] = Font.Value,
            ["font_license"] = FontLicense.Value,
            ["document"] = content
        });
    }

    private static string Fill(string template, IReadOnlyDictionary<string, string> values) =>
        Placeholder.Replace(template, match => values[match.Groups[1].Value]);

    private static string Safe(string value) => value.Length == 0 ? "&nbsp;" : WebUtility.HtmlEncode(value);

    private static string PersianDigits(string value) =>
        new(value.Select(digit => char.IsAsciiDigit(digit) ? (char)('۰' + digit - '0') : digit).ToArray());

    private static Stream OpenResource(string name) =>
        typeof(VehicleDocumentHtml).Assembly.GetManifestResourceStream(ResourcePrefix + name)
        ?? throw new InvalidOperationException($"فایل قالب چاپ برگه پیدا نشد. {name}");

    private static string ReadText(string name)
    {
        using var reader = new StreamReader(OpenResource(name));
        return reader.ReadToEnd();
    }

    private static string Base64(string name)
    {
        using var stream = OpenResource(name);
        using var contents = new MemoryStream();
        stream.CopyTo(contents);
        return Convert.ToBase64String(contents.ToArray());
    }

    private static string DataImage(string name) => "data:image/png;base64," + Base64(name);
}

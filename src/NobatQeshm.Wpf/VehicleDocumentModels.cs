using System.Text.Json.Nodes;

namespace NobatQeshm.Wpf;

public enum VehicleDocumentKind { Commitment, TrafficPermit }

internal sealed record VehicleDocumentRequest(string TransferCode, string PlateNumber, string Series,
    string ClientFirstName, string ClientLastName, string ClientNationalCode, string PowerOfAttorneyNumber);

internal sealed record VehicleDocumentListItem(string Id, string Serial, string Date, string Vehicle, string Plate)
{
    internal static VehicleDocumentListItem FromResponse(JsonObject row) => new(
        row.Text("id", "Id"),
        row.Text("serialNumber"),
        row.Text("createdDate", "createdAt"),
        row.Text("vehicleType"),
        VehicleDocumentHtml.Plate(row));
}

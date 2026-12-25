namespace PaymentService.Models.YandexKassa;

public sealed record CatchNotificationRequest(
    string? Type, string? Event, NotificationObject? Object);

public sealed record NotificationObject(string? Id);

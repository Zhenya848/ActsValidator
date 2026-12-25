using System.Globalization;
using Microsoft.Extensions.Options;
using PaymentService.Options;
using Yandex.Checkout.V3;

namespace PaymentService.Providers.YooKassa;

internal static class YooKassaRegistration
{
    public static IServiceCollection AddYooKassa(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<YandexKassaOptions>()
            .Bind(configuration.GetSection(YandexKassaOptions.YANDEX))
            .Validate(o => o.ShopId > 0 && !string.IsNullOrWhiteSpace(o.SecretKey),
                "Не настроены параметры магазина ЮKassa")
            .Validate<IHostEnvironment>((o, env) => !env.IsProduction() || !o.IsTest,
                "В Production нельзя использовать тестовый магазин")
            .ValidateOnStart();

        services.AddScoped<AsyncClient>(sp =>
        {
            var options = sp.GetRequiredService<IOptions<YandexKassaOptions>>().Value;
            return new Client(options.ShopId.ToString(CultureInfo.InvariantCulture), options.SecretKey).MakeAsync();
        });

        return services.AddScoped<IYooKassaProvider, YooKassaProvider>();
    }
}

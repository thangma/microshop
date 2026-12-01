namespace Shop.BuildingBlocks.Messaging;

/// <summary>Broker coordinates, bound from the <c>Rabbit</c> section (docs/INFRA.md section 3).</summary>
public sealed class RabbitOptions
{
    public const string SectionName = "Rabbit";

    public string Host { get; set; } = string.Empty;

    public int Port { get; set; } = 5672;

    public string VirtualHost { get; set; } = "shop";

    public string User { get; set; } = string.Empty;

    public string Password { get; set; } = string.Empty;
}

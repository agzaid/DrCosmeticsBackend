namespace LumaBeauty.Domain.Inventory;

public sealed class InventoryAdjustment
{
    public long Id { get; set; }
    public string ProductId { get; set; } = string.Empty;
    public string VariantId { get; set; } = string.Empty;
    public int Delta { get; set; }
    public int PreviousStock { get; set; }
    public int NewStock { get; set; }
    public string Reason { get; set; } = string.Empty;
    public string ActorId { get; set; } = string.Empty;
    public string? OrderId { get; set; }
    public DateTime OccurredAtUtc { get; set; }
}

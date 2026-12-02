using System.Windows.Shapes;

namespace MailDesk.DesignSystem.Mail;

/// <summary>識別色 token 的共用規則：頭像與帳號標記以索引選擇 <c>Md.Brush.Identity.N</c>。</summary>
internal static class IdentityColors
{
    public const int Count = 8;

    /// <summary>灰藍，給沒有地址的寄件者。</summary>
    public const int Neutral = 8;

    public static bool IsValid(object value) => value is int index && index is >= 1 and <= Count;

    /// <summary>以動態資源參考識別色，主題切換時跟著更新。</summary>
    public static void Apply(Shape? shape, int identity) =>
        shape?.SetResourceReference(Shape.FillProperty, $"Md.Brush.Identity.{identity}");
}

namespace KameronSushi.Application.Pos;

public static class DeferredPaymentRules
{
    public static bool IsCustomerPaymentPending(decimal total, bool isOnlineCheckout) => total > 0 && !isOnlineCheckout;
    public static void ValidateAmounts(decimal total, decimal paid, decimal cash)
    {
        if (total <= 0 || paid < total || cash < 0 || paid - total > cash)
            throw new ArgumentException("Completa el total del pedido. Solo el efectivo puede generar vuelto.");
    }

    // Caller must hold the order row lock before deciding whether to write payments.
    public static bool ShouldCollect(bool pending, Guid? previousRequest, Guid request, string channel, string status,
        bool hasOnlinePayment = false, bool hasApprovedPayment = false)
    {
        if (request == Guid.Empty) throw new ArgumentException("El identificador del cobro es obligatorio.");
        if (channel is not ("local" or "web") || status is "cancelado" or "borrador" or "pendiente_pago" || hasOnlinePayment)
            throw new ArgumentException("Este pedido no está disponible para cobrar en caja.");
        if (!pending)
        {
            if (previousRequest == request) return false;
            throw new ArgumentException("El pedido ya fue cobrado en otra operación. Actualiza la lista.");
        }
        if (hasApprovedPayment) throw new ArgumentException("Este pedido ya tiene pagos registrados. Revisa sus pagos antes de cobrar.");
        return true;
    }
}

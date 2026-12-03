using System;
using Dynamicweb.Extensibility.Notifications;

namespace WiserReview.DynamicWeb
{
    /// <summary>
    /// Real-time trigger: fires when a webshop checkout completes (payment accepted).
    /// Active when OrderTrigger=checkout. The HTTP call runs in the background so checkout is never slowed down,
    /// and every error is caught so checkout can never fail because of WiserReview.
    /// </summary>
    [Subscribe(Dynamicweb.Ecommerce.Notifications.Ecommerce.Cart.CheckoutDoneOrderIsComplete)]
    public class WiserReviewCheckoutDoneSubscriber : NotificationSubscriber
    {
        public override void OnNotify(string notification, NotificationArgs args)
        {
            try
            {
                var a = args as Dynamicweb.Ecommerce.Notifications.Ecommerce.Cart.CheckoutDoneOrderIsCompleteArgs;
                if (a == null || a.Order == null) return;
                var s = WiserReviewSettings.Load();
                if (!s.Enabled || s.OrderTrigger != "checkout") return;
                OrderDispatcher.SendInBackground(a.Order, s, "checkout");
            }
            catch (Exception ex)
            {
                WiserReviewLog.Error("CheckoutDone subscriber failed", ex);
            }
        }
    }

    /// <summary>
    /// Optional trigger: fires when someone changes an order's state in the Dynamicweb admin (e.g. to "Shipped").
    /// Active when OrderTrigger=state. States written straight into the database by an ERP import do NOT raise this
    /// notification; the catch-up scheduled task covers those.
    /// </summary>
    [Subscribe(Dynamicweb.Ecommerce.Notifications.Ecommerce.Order.State.Changed)]
    public class WiserReviewOrderStateChangedSubscriber : NotificationSubscriber
    {
        public override void OnNotify(string notification, NotificationArgs args)
        {
            try
            {
                var a = args as Dynamicweb.Ecommerce.Notifications.Ecommerce.Order.State.ChangedArgs;
                if (a == null || a.Order == null) return;
                var s = WiserReviewSettings.Load();
                if (!s.Enabled || s.OrderTrigger != "state") return;
                // every status change raises this event (Packing, On hold ...): only the configured state is of interest
                if (!string.Equals(a.Order.StateId, s.OrderStateId, StringComparison.OrdinalIgnoreCase)) return;
                OrderDispatcher.SendInBackground(a.Order, s, "state-changed");
            }
            catch (Exception ex)
            {
                WiserReviewLog.Error("Order state subscriber failed", ex);
            }
        }
    }
}

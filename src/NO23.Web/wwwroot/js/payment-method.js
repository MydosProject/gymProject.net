(() => {
    const initialize = root => {
        if (root.dataset.paymentMethodInitialized) return;
        root.dataset.paymentMethodInitialized = "true";
        const form = root.closest("form");
        const options = Array.from(root.querySelectorAll('input[type="radio"]'));
        const help = root.querySelector("[data-payment-method-help]");
        // One-time orders: cash is paid at the club, so it is offered only with club pickup.
        const cashPickupOnly = root.hasAttribute("data-cash-pickup-only");
        const cash = options.find(option => option.value === "Cash");
        const deliveryRadios = cashPickupOnly && form
            ? Array.from(form.querySelectorAll('input[type="radio"][name$="DeliveryMethod"]'))
            : [];
        const synchronize = () => {
            if (cashPickupOnly && cash) {
                const pickup = deliveryRadios.some(radio => radio.checked && radio.value === "ClubPickup");
                cash.disabled = !pickup;
                if (cash.disabled && cash.checked) cash.checked = false;
            }
            const selected = options.find(option => option.checked && !option.disabled);
            if (!selected) {
                const fallback = options.find(option => !option.disabled);
                if (fallback) fallback.checked = true;
            }
            const isCard = options.some(option => option.checked && option.value === "CreditCard");
            form?.querySelectorAll("[data-payment-submit-label]").forEach(label => {
                label.textContent = isCard ? "Ödemeye geç" : "Siparişi oluştur";
            });
            if (help) help.textContent = isCard
                ? "Siparişini oluşturduğunda iyzico güvenli ödeme ekranına yönlendirilirsin."
                : "Nakit ve havale ödemesi kulüp tarafından onaylanır. Havale hesap bilgileri için kulüple iletişime geç.";
        };
        options.forEach(option => option.addEventListener("change", synchronize));
        deliveryRadios.forEach(radio => radio.addEventListener("change", synchronize));
        synchronize();
    };
    const initializeScope = scope => {
        if (scope.matches?.("[data-payment-method-root]")) initialize(scope);
        scope.querySelectorAll?.("[data-payment-method-root]").forEach(initialize);
    };
    document.addEventListener("DOMContentLoaded", () => {
        initializeScope(document);
        new MutationObserver(mutations => mutations.forEach(mutation =>
            mutation.addedNodes.forEach(node => {
                if (node.nodeType === Node.ELEMENT_NODE) initializeScope(node);
            }))).observe(document.body, { childList: true, subtree: true });
    });
})();

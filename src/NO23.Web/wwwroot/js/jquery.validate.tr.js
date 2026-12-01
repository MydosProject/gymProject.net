(function ($) {
    if (!$ || !$.validator) {
        return;
    }

    $.extend($.validator.messages, {
        required: "Bu alan zorunludur.",
        remote: "Lütfen bu alanı düzeltin.",
        email: "Geçerli bir e-posta adresi girmelisin.",
        url: "Geçerli bir URL girmelisin.",
        date: "Geçerli bir tarih girmelisin.",
        dateISO: "Geçerli bir tarih girmelisin.",
        number: "Lütfen geçerli bir sayı girin.",
        digits: "Lütfen yalnızca rakam girin.",
        creditcard: "Geçerli bir kart numarası girmelisin.",
        equalTo: "Lütfen aynı değeri tekrar girin.",
        extension: "Lütfen geçerli uzantıya sahip bir dosya seçin.",
        maxlength: $.validator.format("En fazla {0} karakter girebilirsin."),
        minlength: $.validator.format("En az {0} karakter girmelisin."),
        rangelength: $.validator.format("{0} ile {1} karakter arasında bir değer girmelisin."),
        range: $.validator.format("{0} ile {1} arasında bir değer girmelisin."),
        max: $.validator.format("En fazla {0} değerini girebilirsin."),
        min: $.validator.format("En az {0} değerini girmelisin.")
    });

    // Text fields show decimals the Turkish way ("82,5"); the server accepts either separator, so the
    // browser must too. Values with a comma decimal are checked here, everything else as before.
    const commaDecimal = /^[+-]?\d+,\d+$/;
    const asNumber = value => Number(String(value).trim().replace(',', '.'));
    const methods = $.validator.methods;
    const original = { number: methods.number, min: methods.min, max: methods.max, range: methods.range };
    const withComma = (name, check) => function (value, element, param) {
        return commaDecimal.test(String(value).trim())
            ? this.optional(element) || check(asNumber(value), param)
            : original[name].call(this, value, element, param);
    };
    methods.number = withComma('number', () => true);
    methods.min = withComma('min', (value, param) => value >= Number(param));
    methods.max = withComma('max', (value, param) => value <= Number(param));
    methods.range = withComma('range', (value, param) => value >= Number(param[0]) && value <= Number(param[1]));
})(window.jQuery);

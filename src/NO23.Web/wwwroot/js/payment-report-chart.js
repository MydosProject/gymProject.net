// Collections vs expenses column chart on the admin payment reports page.
// Drawn as SVG at the container's real width (so text stays crisp on phones) and redrawn on resize.
// Every value is also in the "Tablo olarak göster" table; the tooltip only adds a quicker read.
(() => {
    const figure = document.querySelector("[data-report-chart]");
    const plot = figure?.querySelector(".report-chart-plot");
    const source = document.getElementById("report-chart-data");
    if (!figure || !plot || !source) return;

    const buckets = JSON.parse(source.textContent || "[]");
    const tooltip = figure.querySelector(".report-chart-tooltip");
    const svgNs = "http://www.w3.org/2000/svg";
    const money = new Intl.NumberFormat("tr-TR", { minimumFractionDigits: 2, maximumFractionDigits: 2 });
    const compact = new Intl.NumberFormat("tr-TR", { notation: "compact", maximumFractionDigits: 1 });
    const height = 280;
    const margin = { top: 14, right: 8, bottom: 32, left: 52 };

    const el = (name, attributes = {}, parent) => {
        const node = document.createElementNS(svgNs, name);
        for (const [key, value] of Object.entries(attributes)) node.setAttribute(key, String(value));
        parent?.appendChild(node);
        return node;
    };

    // Round axis steps: 1, 2, 2.5, 5 × 10^n, four or five gridlines.
    const scaleFor = max => {
        if (max <= 0) return { top: 1, step: 0.25 };
        const raw = max / 4;
        const magnitude = 10 ** Math.floor(Math.log10(raw));
        const residual = raw / magnitude;
        const nice = residual <= 1 ? 1 : residual <= 2 ? 2 : residual <= 2.5 ? 2.5 : residual <= 5 ? 5 : 10;
        const step = nice * magnitude;
        return { top: Math.ceil(max / step) * step, step };
    };

    // Column with a 4px rounded data end and a square foot on the baseline.
    const column = (x, y, width, barHeight) => {
        const r = Math.min(4, width / 2, barHeight);
        const bottom = y + barHeight;
        return `M${x},${bottom}V${y + r}Q${x},${y} ${x + r},${y}H${x + width - r}Q${x + width},${y} ${x + width},${y + r}V${bottom}Z`;
    };

    const showTooltip = (bucket, centerX, plotWidth) => {
        if (!tooltip) return;
        tooltip.replaceChildren();
        const title = document.createElement("p");
        title.className = "report-tooltip-title";
        title.textContent = bucket.t;
        tooltip.appendChild(title);
        const net = bucket.c - bucket.e;
        for (const [label, value, key] of [["Tahsilat", bucket.c, "is-collected"], ["Gider", bucket.e, "is-expense"], ["Net", net, ""]]) {
            const row = document.createElement("p");
            row.className = "report-tooltip-row";
            const swatch = document.createElement("span");
            swatch.className = `report-tooltip-key ${key}`;
            const amount = document.createElement("strong");
            amount.textContent = `${money.format(value)} ₺`;
            const name = document.createElement("span");
            name.textContent = label;
            row.append(swatch, amount, name);
            tooltip.appendChild(row);
        }
        tooltip.hidden = false;
        const box = tooltip.getBoundingClientRect();
        // Positioned inside the figure, over the top of the hovered band and kept within the plot.
        const left = Math.min(Math.max(centerX - box.width / 2, 0), Math.max(0, plotWidth - box.width));
        tooltip.style.left = `${plot.offsetLeft + left}px`;
        tooltip.style.top = `${plot.offsetTop + margin.top}px`;
    };

    const hideTooltip = () => { if (tooltip) tooltip.hidden = true; };

    const render = () => {
        const width = Math.max(plot.clientWidth, 260);
        const innerWidth = width - margin.left - margin.right;
        const innerHeight = height - margin.top - margin.bottom;
        const max = Math.max(0, ...buckets.map(bucket => Math.max(bucket.c, bucket.e)));
        const { top, step } = scaleFor(max);
        const y = value => margin.top + innerHeight - (value / top) * innerHeight;
        const band = innerWidth / buckets.length;
        const barWidth = Math.max(2, Math.min(24, (band * 0.72 - 2) / 2));

        const svg = el("svg", { width, height, viewBox: `0 0 ${width} ${height}`, "aria-hidden": "true", class: "report-chart-svg" });

        for (let index = 0; index <= Math.round(top / step); index++) {
            const value = index * step;
            const lineY = Math.round(y(value)) + 0.5;
            el("line", { x1: margin.left, x2: width - margin.right, y1: lineY, y2: lineY, class: value === 0 ? "report-axis" : "report-grid" }, svg);
            const label = el("text", { x: margin.left - 8, y: lineY + 4, "text-anchor": "end", class: "report-tick" }, svg);
            label.textContent = value === 0 ? "0" : compact.format(value);
        }

        const labelEvery = Math.max(1, Math.ceil(buckets.length / Math.max(1, Math.floor(innerWidth / 64))));
        const highlight = el("rect", { y: margin.top, height: innerHeight, width: band, class: "report-hover-band", visibility: "hidden" }, svg);

        buckets.forEach((bucket, index) => {
            const bandX = margin.left + index * band;
            const center = bandX + band / 2;
            const pairX = center - barWidth - 1;
            [[bucket.c, "is-collected", pairX], [bucket.e, "is-expense", pairX + barWidth + 2]].forEach(([value, css, x]) => {
                const barHeight = (value / top) * innerHeight;
                if (barHeight > 0) el("path", { d: column(x, y(value), barWidth, Math.max(barHeight, 1)), class: `report-column ${css}` }, svg);
            });

            if (index % labelEvery === 0) {
                const label = el("text", { x: center, y: height - 10, "text-anchor": "middle", class: "report-tick" }, svg);
                label.textContent = bucket.l;
            }

            // The whole band is the hit target, not the thin columns.
            const hit = el("rect", { x: bandX, y: margin.top, width: band, height: innerHeight, class: "report-hit", tabindex: 0, role: "img" }, svg);
            hit.setAttribute("aria-label", `${bucket.t}: tahsilat ${money.format(bucket.c)} ₺, gider ${money.format(bucket.e)} ₺`);
            const enter = () => {
                highlight.setAttribute("x", bandX);
                highlight.setAttribute("visibility", "visible");
                showTooltip(bucket, center, width);
            };
            hit.addEventListener("pointerenter", enter);
            hit.addEventListener("focus", enter);
            hit.addEventListener("pointerleave", () => { highlight.setAttribute("visibility", "hidden"); hideTooltip(); });
            hit.addEventListener("blur", () => { highlight.setAttribute("visibility", "hidden"); hideTooltip(); });
        });

        plot.replaceChildren(svg);
    };

    let lastWidth = 0;
    new ResizeObserver(() => {
        if (plot.clientWidth === lastWidth) return;
        lastWidth = plot.clientWidth;
        hideTooltip();
        render();
    }).observe(plot);
    render();
})();

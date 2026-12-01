// Renders [data-chart] elements with ECharts. The server sends a plain option (no functions) plus tooltip text per
// series/data index and the URL each data index opens; this file turns those into formatters and click handlers.
window.householdApp ??= {};

(() => {
    if (window.householdApp.chartsBound) return;
    window.householdApp.chartsBound = true;

    const css = (name) => getComputedStyle(document.documentElement).getPropertyValue(name).trim();

    // Recessive axes and grid in the app's ink; data colors come from the option itself.
    const theme = () => ({
        backgroundColor: 'transparent',
        textStyle: { color: css('--text-secondary'), fontFamily: css('--font-body') },
        legend: { textStyle: { color: css('--text-secondary') }, itemWidth: 12, itemHeight: 8, icon: 'roundRect' },
        tooltip: {
            backgroundColor: css('--menu-bg'),
            borderColor: css('--input-border'),
            textStyle: { color: css('--text-primary') },
        },
        categoryAxis: {
            axisLine: { lineStyle: { color: css('--input-border') } },
            axisLabel: { color: css('--text-secondary') },
            splitLine: { show: false },
        },
        valueAxis: {
            axisLine: { show: false },
            axisLabel: { color: css('--text-secondary') },
            splitLine: { lineStyle: { color: css('--border-color') } },
        },
    });

    // A boosted navigation runs echarts.min.js again and replaces window.echarts, so the theme follows the instance.
    let themedEcharts = null;
    const charts = new Map();

    function init(el) {
        if (charts.has(el) || !window.echarts) return;
        if (themedEcharts !== window.echarts) {
            echarts.registerTheme('household', theme());
            themedEcharts = window.echarts;
        }
        const spec = JSON.parse(el.dataset.chart);
        const locale = (el.dataset.locale || '').toLowerCase().startsWith('pt') ? 'PT-br' : 'EN';
        const chart = echarts.init(el, 'household', { renderer: 'svg', locale });
        const option = spec.option;
        const tips = spec.tooltips || [];

        const money = (v) => `${el.dataset.currency || ''} ${new Intl.NumberFormat(el.dataset.locale || undefined, { minimumFractionDigits: 2, maximumFractionDigits: 2 }).format(v)}`.trim();
        if (option.tooltip && spec.nameValueTooltip) {
            // Treemap and sankey items: their own name (or link ends) and the amount.
            option.tooltip.formatter = (p) => {
                const label = p.data && p.data.source ? `${p.data.source} → ${p.data.target}` : (p.treePathInfo ? p.treePathInfo.slice(1).map(n => n.name).join(' › ') : p.name);
                return `${escapeHtml(label)}: ${escapeHtml(money(p.value))}`;
            };
        } else if (option.tooltip && tips.length) {
            option.tooltip.formatter = (params) => {
                const list = Array.isArray(params) ? params : [params];
                return list
                    .map(p => `${p.marker}${escapeHtml(tips[p.seriesIndex]?.[p.dataIndex] ?? '')}`)
                    .join('<br>');
            };
        }
        if (spec.moneyAxis) {
            const compact = new Intl.NumberFormat(el.dataset.locale || undefined, { notation: 'compact', maximumFractionDigits: 1 });
            for (const axis of [option.xAxis, option.yAxis]) {
                if (axis && axis.type === 'value') axis.axisLabel = { ...(axis.axisLabel || {}), formatter: (v) => compact.format(v) };
            }
        }
        option.animationDuration ??= 400;
        chart.setOption(option);

        if (spec.clicks) {
            chart.on('click', (p) => {
                const url = spec.clicks[p.dataIndex];
                if (!url) return;
                if (spec.clickTarget && window.htmx) {
                    htmx.ajax('GET', url, { target: spec.clickTarget, swap: 'innerHTML' })
                        .then(() => document.querySelector(spec.clickTarget)?.scrollIntoView({ behavior: 'smooth', block: 'start' }));
                } else {
                    window.location.href = url;
                }
            });
        }

        const observer = new ResizeObserver(() => chart.resize());
        observer.observe(el);
        charts.set(el, { chart, observer });
    }

    function dispose(root) {
        for (const [el, { chart, observer }] of charts) {
            if (root === el || root.contains(el)) {
                observer.disconnect();
                chart.dispose();
                charts.delete(el);
            }
        }
    }

    function escapeHtml(s) {
        return String(s).replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
    }

    const initIn = (root) => {
        if (root instanceof Element && root.matches('[data-chart]')) init(root);
        root.querySelectorAll?.('[data-chart]').forEach(init);
    };

    document.addEventListener('htmx:load', (e) => initIn(e.detail?.elt ?? document));
    document.addEventListener('htmx:beforeCleanupElement', (e) => { if (e.target instanceof Element) dispose(e.target); });
    if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', () => initIn(document));
    else initIn(document);
})();

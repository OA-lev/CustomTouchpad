function (r) {
    'use strict';
    // This function body is an embedded constant. All external values are CDP JSON arguments.
    const norm = s => String(s ?? '').replace(/\s+/g, ' ').trim();
    const origin = d => /^https?:$/.test(d.location.protocol) ? d.location.origin : 'opaque:' + d.location.href.split('#')[0]; // mirrors BrowserSession.OriginOf; Electron reports file: origin as "file://", not 'null'
    const fail = (message, unsupported = false) => ({ error: message, unsupported, sent: false });
    const store = this.__electronMotorState ??= { next: 0, nodes: new Map() };
    const SEMANTIC = 'input,textarea,button,select,option,a[href],[contenteditable=true],[role=button],[role=switch],[role=option],[role=checkbox],[role=radio]';
    // Role-less element with an own pointer cursor (React onClick div): the outermost such element outside any semantic control.
    const clickable = e => e.nodeType === 1 && !e.hasAttribute('role') && e !== e.ownerDocument.body && !e.closest(SEMANTIC)
        && e.ownerDocument.defaultView.getComputedStyle(e).cursor === 'pointer'
        && !(e.parentElement && e.parentElement !== e.ownerDocument.body && e.ownerDocument.defaultView.getComputedStyle(e.parentElement).cursor === 'pointer');
    const role = e => e.getAttribute('role') || ({ BUTTON: 'button', TEXTAREA: 'textbox', SELECT: 'combobox', OPTION: 'option' }[e.tagName])
        || (e.tagName === 'INPUT' ? (['checkbox', 'radio'].includes(e.type) ? e.type : ['button', 'submit', 'reset'].includes(e.type) ? 'button' : 'textbox')
            : e.isContentEditable ? 'textbox' : e.tagName === 'A' && e.hasAttribute('href') ? 'link' : clickable(e) ? 'clickable' : '');
    const name = e => {
        if (e.hasAttribute('aria-label')) return norm(e.getAttribute('aria-label'));
        if (e.hasAttribute('aria-labelledby')) return norm(e.getAttribute('aria-labelledby').split(/\s+/).map(id => e.ownerDocument.getElementById(id)?.textContent || '').join(' '));
        if (e.labels?.length) return norm(Array.from(e.labels).map(l => l.textContent).join(' '));
        if (e.tagName === 'INPUT') return norm(['button', 'submit', 'reset'].includes(e.type) ? e.value : e.getAttribute('title') || '');
        // An unlabeled select must not be named by its concatenated option texts (changes whenever the list changes).
        if (e.tagName === 'SELECT') return norm(e.getAttribute('title') || '');
        // First non-empty text node only (layout independent): trailing state text ("On"/"Off") would rename the
        // element whenever it is toggled.
        if (!e.hasAttribute('role') && clickable(e)) {
            const walker = e.ownerDocument.createTreeWalker(e, NodeFilter.SHOW_TEXT);
            for (let t = walker.nextNode(); t; t = walker.nextNode()) if (t.data.trim()) return norm(t.data);
            return norm(e.getAttribute('title') || '');
        }
        return norm(e.textContent || e.getAttribute('title') || '');
    };
    const visibleSelf = e => {
        if (e.tagName === 'OPTION') return !!e.closest('select') && visible(e.closest('select'));
        if (!e.isConnected || !e.getClientRects().length) return false;
        for (let n = e; n && n.nodeType === 1; n = n.parentElement) {
            const s = n.ownerDocument.defaultView.getComputedStyle(n);
            if (s.display === 'none' || s.visibility === 'hidden' || s.visibility === 'collapse' || n.hidden || n.getAttribute('aria-hidden') === 'true') return false;
        }
        return true;
    };
    // Styled checkbox/radio (common in React UIs): the native input is display:none and the user acts on its label.
    // A visible associated label stands in for visibility, geometry and the click; the state is still read from the input.
    const proxyLabel = e => e.tagName === 'INPUT' && ['checkbox', 'radio'].includes(e.type) && !visibleSelf(e)
        ? Array.from(e.labels || []).find(visibleSelf) || null : null;
    const visible = e => visibleSelf(e) || !!proxyLabel(e);
    const enabled = e => !e.matches(':disabled') && !e.closest('[inert],[aria-disabled="true"],select:disabled');
    const text = e => {
        const value = e.matches('input,textarea,select') ? e.value : e.isContentEditable ? e.textContent : e.innerText ?? e.textContent;
        if (String(value).length > 65536) throw new Error('Öğe metni boyut sınırını aşıyor.');
        return String(value ?? '');
    };
    const state = e => e.matches('input[type=checkbox]') ? (e.indeterminate ? 'mixed' : e.checked ? 'true' : 'false')
        : e.matches('input[type=radio]') ? String(e.checked)
        : e.getAttribute('aria-checked') ?? e.getAttribute('aria-selected') ?? (e.tagName === 'OPTION' ? String(e.selected) : '');
    const inside = e => {
        const b = e.getBoundingClientRect(), w = e.ownerDocument.defaultView;
        if (b.top < 0 || b.left < 0 || b.bottom > w.innerHeight || b.right > w.innerWidth) return false;
        for (let n = e.parentElement; n; n = n.parentElement) {
            const s = w.getComputedStyle(n), a = n.getBoundingClientRect();
            if (/(auto|scroll|hidden|clip)/.test(s.overflowY) && (b.top < a.top || b.bottom > a.bottom)) return false;
            if (/(auto|scroll|hidden|clip)/.test(s.overflowX) && (b.left < a.left || b.right > a.right)) return false;
        }
        return true;
    };
    const limit = d => { if (d.getElementsByTagName('*').length > 10000) throw new Error('DOM ağaç tarama sınırı aşıldı (10000).'); };
    function docFor(s) {
        let d = document;
        if (origin(d) !== r.pageOrigin) throw new Error('Sayfanın origin bilgisi değişti.');
        if (s.frames.length > 8) throw new Error('Çerçeve derinliği sınırı aşıldı.');
        for (const f of s.frames) {
            limit(d);
            const matches = d.querySelectorAll(f.css);
            if (matches.length > 1) throw new Error('Çerçeve seçicisi birden fazla öğeyle eşleşiyor.');
            if (!matches.length) return null;
            const element = matches[0];
            d = element.contentDocument;
            if (!d) throw new Error('Farklı origin veya erişilemeyen iframe desteklenmiyor.');
            if (origin(d) !== f.origin) throw new Error('Çerçevenin origin bilgisi değişti.');
        }
        if (d && origin(d) !== s.origin) throw new Error('Öğenin origin bilgisi değişti.');
        return d;
    }
    function resolve(s) {
        const d = docFor(s);
        if (!d) return null;
        limit(d);
        const all = d.querySelectorAll(s.css);
        if (all.length > 5000) throw new Error('Seçici tarama sınırı aşıldı (5000).');
        const matches = Array.from(all).filter(e => (!s.role || role(e) === s.role) && (!s.name || name(e) === s.name));
        if (matches.length > 1) throw new Error('Seçici birden fazla öğeyle eşleşiyor');
        return matches[0] || null;
    }
    function snapshot(e, token) {
        if (!e) return { found: false, sent: false };
        if (e.matches('input[type=password]')) return fail('Parola alanı desteklenmiyor.', true);
        if (!token) {
            token = String(++store.next); store.nodes.set(token, e);
            if (store.nodes.size > 128) store.nodes.delete(store.nodes.keys().next().value);
        }
        return { found: true, token, value: text(e), state: state(e), visible: visible(e), enabled: enabled(e), inside: inside(e), sent: false };
    }
    const quoted = value => '"' + String(value).replace(/\\/g, '\\\\').replace(/"/g, '\\"').replace(/\n/g, '\\a ') + '"';
    function cssFor(e) {
        if (e.id) return '#' + CSS.escape(e.id);
        if (e.hasAttribute('data-testid')) return '[data-testid=' + quoted(e.getAttribute('data-testid')) + ']';
        let css = e.tagName.toLowerCase();
        if (e.getAttribute('role')) css += '[role=' + quoted(e.getAttribute('role')) + ']';
        if (e.getAttribute('name')) css += '[name=' + quoted(e.getAttribute('name')) + ']';
        const ancestor = e.parentElement?.closest('section[aria-label],fieldset[aria-label],[role=region][aria-label]');
        if (ancestor) css = ancestor.tagName.toLowerCase() + '[aria-label=' + quoted(ancestor.getAttribute('aria-label')) + '] ' + css;
        return css;
    }
    // Positional fallback for elements the semantic selector cannot single out (unnamed icon buttons, unlabeled selects).
    // Role and name are still checked on resolve, so a layout change yields "not found" unless an equal-named sibling moves in.
    function structuralCss(e) {
        const parts = [];
        for (let n = e; n && n.nodeType === 1; n = n.parentElement) {
            if (n !== e && n.id) { parts.unshift('#' + CSS.escape(n.id)); break; }
            if (n === n.ownerDocument.documentElement) { parts.unshift('html'); break; }
            let i = 1;
            for (let s = n.previousElementSibling; s; s = s.previousElementSibling) if (s.tagName === n.tagName) i++;
            parts.unshift(n.tagName.toLowerCase() + ':nth-of-type(' + i + ')');
        }
        return parts.join(' > ');
    }
    function info(e, frames) {
        let selector = { css: cssFor(e), role: role(e), name: name(e), origin: origin(e.ownerDocument), frames };
        let ambiguous = false;
        try { resolve(selector); } catch (ex) { if (String(ex.message).includes('birden fazla')) ambiguous = true; else throw ex; }
        // ambiguous stays true: the css is then positional and the recorder must warn (a reordered list with equal
        // names would pass the role/name check on another row) and ask for explicit confirmation.
        if (ambiguous) {
            const positional = { ...selector, css: structuralCss(e) };
            try { if (resolve(positional) === e) selector = positional; } catch (ex) { }
        }
        const b = (proxyLabel(e) || e).getBoundingClientRect();
        const actions = e.matches('input[type=password],input[type=hidden]') ? [] : ['WaitForElement', 'WaitForElementGone', 'WaitForText', 'ScrollIntoView'];
        if (actions.length && enabled(e)) {
            if (!e.readOnly && e.getAttribute('aria-readonly') !== 'true' && (e.tagName === 'TEXTAREA' || e.tagName === 'INPUT' && ['text','search','email','url','tel','number'].includes(e.type) || e.isContentEditable))
                actions.push('SetText', 'AppendText', 'ClearText');
            if (['button','link','clickable'].includes(role(e))) actions.push('InvokeElement');
            if (e.matches('input[type=checkbox],[role=switch],[role=checkbox]') && ['true','false'].includes(state(e))) actions.push('ToggleOn', 'ToggleOff');
            if (role(e) === 'radio' && ['true','false'].includes(state(e))) actions.push('ToggleOn', 'SelectItem');
            if (e.tagName === 'SELECT' && !e.multiple || role(e) === 'option' && !e.closest('select[multiple]')) actions.push('SelectItem');
        }
        return { selector, ambiguous, actions, enabled: enabled(e), visible: visible(e), x: b.x, y: b.y, width: b.width, height: b.height };
    }
    let didMutate = false;
    try {
        if (origin(document) !== r.pageOrigin) return fail('Sayfanın origin bilgisi değişti.');
        if (r.op === 'pointCoordinates') {
            if (r.x < 0 || r.y < 0 || r.x >= innerWidth || r.y >= innerHeight) return fail('Nokta görünüm alanı dışında.');
            return { x: Math.floor(r.x + scrollX), y: Math.floor(r.y + scrollY) };
        }
        if (r.op === 'inspect') {
            let nodes = 0;
            const elements = [], notices = [];
            function walk(d, frames) {
                limit(d); nodes += d.getElementsByTagName('*').length;
                if (nodes > 10000) throw new Error('DOM ağaç tarama sınırı aşıldı (10000).');
                for (const e of d.querySelectorAll(SEMANTIC)) {
                    if (elements.length >= 200) throw new Error('İnceleme öğe sınırı aşıldı (200).');
                    if (!e.matches('input[type=password],input[type=hidden]')) elements.push(info(e, frames));
                }
                for (const e of d.body ? d.body.querySelectorAll('*') : []) {
                    if (!clickable(e) || !visibleSelf(e)) continue;
                    if (elements.length >= 200) throw new Error('İnceleme öğe sınırı aşıldı (200).');
                    elements.push(info(e, frames));
                }
                for (const f of d.querySelectorAll('iframe,frame')) {
                    if (frames.length >= 8) throw new Error('Çerçeve derinliği sınırı aşıldı.');
                    if (!f.contentDocument) { notices.push('Farklı origin veya erişilemeyen iframe atlandı.'); continue; }
                    const path = [...frames, { css: cssFor(f), origin: origin(f.contentDocument) }];
                    walk(f.contentDocument, path);
                }
            }
            walk(document, []);
            return { elements, notice: notices.join(' ') || 'Etkileşimli öğeler semantik seçicileriyle okundu.' };
        }
        if (r.op === 'point') {
            let e = this.__electronMotorPoint;
            if (!e || !e.isConnected) return fail('Noktadaki öğe artık bağlı değil.');
            if (e.nodeType !== 1) e = e.parentElement;
            // A label hit stands for its control (styled checkbox/radio), as the browser forwards the click to it.
            const pointTarget = n => {
                if (!n) return n;
                const semantic = n.closest('input,textarea,button,select,option,a[href],[contenteditable=true],[role]') || n.closest('label')?.control;
                if (semantic) return semantic;
                for (let c = n; c && c.nodeType === 1; c = c.parentElement) if (clickable(c)) return c;
                return n;
            };
            e = pointTarget(e);
            const frames = [];
            for (let w = e.ownerDocument.defaultView; w !== window;) {
                const frame = w.frameElement;
                if (!frame || frames.length >= 8) return fail('Noktadaki çerçeve desteklenmiyor.', true);
                frames.unshift({ css: cssFor(frame), origin: origin(w.document) }); w = frame.ownerDocument.defaultView;
            }
            // Reject a stale point (layout/scroll changed between the CDP hit-test and read).
            let d = document, px = r.x, py = r.y, expected = d.elementFromPoint(px, py);
            for (let depth = 0; expected?.matches('iframe,frame'); depth++) {
                if (depth >= 8 || !expected.contentDocument) return fail('Noktadaki çerçeve desteklenmiyor.', true);
                const bounds = expected.getBoundingClientRect(); px -= bounds.x + expected.clientLeft; py -= bounds.y + expected.clientTop;
                d = expected.contentDocument; expected = d.elementFromPoint(px, py);
            }
            expected = pointTarget(expected);
            if (e !== expected) return fail('Noktadaki öğe kaydırma veya yerleşim sırasında değişti; yeniden seçin.');
            return { element: info(e, frames) };
        }
        const e = resolve(r.selector);
        if (r.op === 'snapshot') return snapshot(e);
        if (r.op === 'read') {
            if (!e || e !== store.nodes.get(r.token)) return fail('Öğe kimliği değişti veya öğe kapandı.');
            return snapshot(e, r.token);
        }
        if (r.op !== 'mutate') return fail('Desteklenmeyen DOM işlemi.', true);
        if (!e || e !== store.nodes.get(r.token)) return fail('Yazmadan önce öğe kimliği değişti; gönderilmedi.');
        // Re-resolve and re-read immediately before changing anything, in the same JS task.
        if (text(e) !== r.expectedValue || state(e) !== r.expectedState) return fail('Son okumadan sonra değer değişti; gönderilmedi.');
        if (!visible(e) || !enabled(e)) return fail('Öğe görünür veya etkin değil; gönderilmedi.');
        let wanted = null, verifyState = false;
        if (['SetText', 'AppendText', 'ClearText'].includes(r.kind)) {
            if (e.matches('input[type=password]')) return fail('Parola alanı desteklenmiyor.', true);
            if (e.readOnly || e.getAttribute('aria-readonly') === 'true') return fail('Salt okunur alana yazılamaz.');
            const input = e.tagName === 'TEXTAREA' || (e.tagName === 'INPUT' && ['text','search','email','url','tel','number'].includes(e.type));
            if (!input && !e.isContentEditable) return fail('Bu öğe metin yazmayı desteklemiyor.', true);
            wanted = r.kind === 'ClearText' ? '' : r.kind === 'AppendText' ? text(e) + r.text : r.text;
            if (wanted.length > 65536) return fail('Yazı boyutu sınırı aşıldı.');
            if (input) {
                const w = e.ownerDocument.defaultView;
                const prototype = e.tagName === 'TEXTAREA' ? w.HTMLTextAreaElement.prototype : w.HTMLInputElement.prototype;
                didMutate = true;
                Object.getOwnPropertyDescriptor(prototype, 'value').set.call(e, wanted);
            } else { didMutate = true; e.textContent = wanted; }
            e.dispatchEvent(new e.ownerDocument.defaultView.Event('input', { bubbles: true, composed: true }));
            e.dispatchEvent(new e.ownerDocument.defaultView.Event('change', { bubbles: true, composed: true }));
        } else if (r.kind === 'ToggleOn' || r.kind === 'ToggleOff') {
            wanted = r.kind === 'ToggleOn' ? 'true' : 'false';
            if (e.matches('input[type=radio]') && r.kind === 'ToggleOff') return fail('Radio düğmesi kapatılamaz; grubun başka seçeneğini seçin.', true);
            if (!e.matches('input[type=checkbox],input[type=radio],[role=switch],[role=checkbox],[role=radio]') || !['true','false'].includes(state(e)))
                return fail('Bu öğe ikili aç/kapat durumunu sunmuyor.', true);
            if (state(e) === wanted) return { ...snapshot(e, r.token), sent: false, wanted, noChange: true };
            didMutate = true; (proxyLabel(e) || e).click();
        } else if (r.kind === 'SelectItem') {
            if (e.tagName === 'SELECT') {
                if (e.multiple) return fail('Çoklu seçim desteklenmiyor.', true);
                const matches = Array.from(e.options).filter(o => o.value === r.text || name(o) === r.text);
                if (matches.length > 1) return fail('Seçici birden fazla öğeyle eşleşiyor');
                if (!matches.length || matches[0].matches(':disabled')) return fail('Seçenek bulunamadı veya etkin değil.');
                wanted = matches[0].value;
                if (Array.from(e.options).filter(o => o.value === wanted).length !== 1) return fail('Seçici birden fazla öğeyle eşleşiyor');
                if (e.value === wanted) return { ...snapshot(e, r.token), sent: false, wanted, noChange: true };
                const w = e.ownerDocument.defaultView;
                didMutate = true;
                Object.getOwnPropertyDescriptor(w.HTMLSelectElement.prototype, 'value').set.call(e, wanted);
                e.dispatchEvent(new w.Event('input', { bubbles: true })); e.dispatchEvent(new w.Event('change', { bubbles: true }));
            } else if (role(e) === 'radio') {
                wanted = 'true'; verifyState = true;
                if (state(e) === 'true') return { ...snapshot(e, r.token), sent: false, wanted, verifyState, noChange: true };
                didMutate = true; (proxyLabel(e) || e).click();
            } else if (role(e) === 'option') {
                wanted = 'true'; verifyState = true;
                if (state(e) === 'true') return { ...snapshot(e, r.token), sent: false, wanted, verifyState, noChange: true };
                if (e.tagName === 'OPTION') {
                    const select = e.closest('select');
                    if (!select || select.multiple || select.disabled) return fail('Üst select uygun değil veya çoklu seçim desteklenmiyor.', true);
                    if (Array.from(select.options).filter(o => o.value === e.value).length !== 1) return fail('Seçici birden fazla öğeyle eşleşiyor');
                    const w = e.ownerDocument.defaultView;
                    didMutate = true;
                    Object.getOwnPropertyDescriptor(w.HTMLSelectElement.prototype, 'value').set.call(select, e.value);
                    select.dispatchEvent(new w.Event('input', { bubbles: true })); select.dispatchEvent(new w.Event('change', { bubbles: true }));
                } else { didMutate = true; e.click(); }
            } else return fail('Bu öğe seçim desteklemiyor.', true);
        } else if (r.kind === 'ScrollIntoView') {
            didMutate = true; e.scrollIntoView({ block: 'center', inline: 'nearest', behavior: 'instant' });
        } else if (r.kind === 'InvokeElement') {
            if (!['button','link','clickable'].includes(role(e))) return fail('Bu öğe çağırma işlemini desteklemiyor.', true);
            didMutate = true; e.click();
        } else return fail('Adım türü desteklenmiyor.', true);
        return { sent: true, wanted, verifyState };
    } catch (ex) {
        // Exceptions after mutation are treated conservatively by the caller. Never retry.
        return { error: ex.message || String(ex), unsupported: String(ex.message).includes('desteklenmiyor'), sent: didMutate, indeterminate: didMutate };
    }
}

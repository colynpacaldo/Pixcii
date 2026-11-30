window.pixciiCanvas = (() => {
    const instances = new WeakMap();

    function createEmptyState() {
        return {
            revision: -1,
            mode: "ascii",
            cols: 1,
            rows: 1,
            glyphs: null,
            colors: [],
            showGrid: true,
            fontSizePx: 11,
            fontAspectRatio: 0.50,
            zoomPercent: 100,
            editable: false,
            lightBackground: false,
            tool: "pencil",
            primaryColor: "#E5A030",
            activeGlyph: "@"
        };
    }

    function applyIncomingState(inst, incoming) {
        const prev = inst.state;
        const nextSyncVersion = incoming.syncVersion ?? 0;
        if (nextSyncVersion < inst.lastSyncVersion) return;
        inst.lastSyncVersion = nextSyncVersion;

        const nextRevision = incoming.revision ?? 0;
        const dimensionsChanged = prev.cols !== incoming.cols || prev.rows !== incoming.rows || prev.mode !== incoming.mode;

        if (nextRevision !== inst.lastRevision || dimensionsChanged) {
            inst.lastRevision = nextRevision;
            prev.mode = incoming.mode || "ascii";
            prev.cols = Math.max(1, incoming.cols || 1);
            prev.rows = Math.max(1, incoming.rows || 1);
            prev.glyphs = incoming.glyphs ? incoming.glyphs.slice() : null;
            prev.colors = incoming.colors ? incoming.colors.slice() : [];
        }

        prev.showGrid = Boolean(incoming.showGrid);
        prev.fontSizePx = Math.max(6, incoming.fontSizePx || 11);
        prev.fontAspectRatio = Math.max(0.2, Math.min(1.5, incoming.fontAspectRatio || 0.50));
        prev.zoomPercent = Math.max(40, Math.min(250, incoming.zoomPercent || 100));
        prev.editable = Boolean(incoming.editable);
        prev.lightBackground = Boolean(incoming.lightBackground);
        prev.tool = (incoming.tool || "pencil").toLowerCase();
        prev.primaryColor = incoming.primaryColor || "#E5A030";
        prev.activeGlyph = incoming.activeGlyph && incoming.activeGlyph.length > 0
            ? incoming.activeGlyph[0]
            : "@";
    }

    function computeGeometry(inst) {
        const { state } = inst;
        const dpr = window.devicePixelRatio || 1;
        const zoom = state.zoomPercent / 100.0;
        const stageEl = inst.canvas.closest(".pixcii-stage-viewport") || inst.canvas.closest(".pixcii-checkerboard");

        let availW = 448;
        let availH = 448;
        if (stageEl && stageEl.clientWidth > 0) {
            const cs = getComputedStyle(stageEl);
            const padX = (parseFloat(cs.paddingLeft) || 0) + (parseFloat(cs.paddingRight) || 0);
            const padY = (parseFloat(cs.paddingTop) || 0) + (parseFloat(cs.paddingBottom) || 0);
            availW = Math.max(120, stageEl.clientWidth - padX - 4);
            availH = stageEl.clientHeight > 0
                ? Math.max(120, stageEl.clientHeight - padY - 4)
                : availW;
        }

        const cellRatio = state.mode === "pixel" ? 1.0 : 1.0 / (state.fontAspectRatio || 0.50);
        const aspect = Math.max(0.05, state.cols / Math.max(0.05, state.rows * cellRatio));

        let baseWidth;
        let baseHeight;
        if (availW / availH > aspect) {
            baseHeight = availH;
            baseWidth = availH * aspect;
        } else {
            baseWidth = availW;
            baseHeight = availW / aspect;
        }

        const cssWidth = Math.max(1, Math.round(baseWidth * zoom));
        const cssHeight = Math.max(1, Math.round(baseHeight * zoom));

        return {
            cssWidth,
            cssHeight,
            pixelWidth: Math.max(1, Math.round(cssWidth * dpr)),
            pixelHeight: Math.max(1, Math.round(cssHeight * dpr)),
            dpr,
            zoom,
            cellW: baseWidth / state.cols,
            cellH: baseHeight / state.rows
        };
    }

    function render(inst) {
        const { canvas, ctx, state } = inst;
        const geo = computeGeometry(inst);
        inst.geometry = geo;

        if (canvas.width !== geo.pixelWidth || canvas.height !== geo.pixelHeight) {
            canvas.width = geo.pixelWidth;
            canvas.height = geo.pixelHeight;
        }
        canvas.style.width = `${geo.cssWidth}px`;
        canvas.style.height = `${geo.cssHeight}px`;
        canvas.style.cursor = state.editable ? "crosshair" : "default";

        if (state.mode === "pixel") {
            renderPixel(inst, geo);
        } else {
            renderAscii(inst, geo);
        }
    }

    function renderPixel(inst, geo) {
        const { ctx, state } = inst;
        const { cols, rows, colors, showGrid, editable } = state;
        const w = geo.pixelWidth;
        const h = geo.pixelHeight;

        ctx.setTransform(1, 0, 0, 1, 0, 0);
        ctx.imageSmoothingEnabled = false;
        ctx.clearRect(0, 0, w, h);

        drawPixelLayer(ctx, cols, rows, w, h, colors);

        if (showGrid && cols > 0 && rows > 0) {
            ctx.save();
            ctx.strokeStyle = "rgba(150, 146, 139, 0.25)";
            ctx.lineWidth = Math.max(1, Math.round(geo.dpr));
            ctx.beginPath();
            for (let c = 1; c < cols; c++) {
                const x = Math.floor((c * w) / cols) + 0.5;
                ctx.moveTo(x, 0);
                ctx.lineTo(x, h);
            }
            for (let r = 1; r < rows; r++) {
                const y = Math.floor((r * h) / rows) + 0.5;
                ctx.moveTo(0, y);
                ctx.lineTo(w, y);
            }
            ctx.stroke();
            ctx.restore();
        }

        if (editable && inst.hoverCell) {
            const { row, col } = inst.hoverCell;
            if (row >= 0 && row < rows && col >= 0 && col < cols) {
                const x0 = Math.floor((col * w) / cols);
                const y0 = Math.floor((row * h) / rows);
                const cw = Math.max(1, Math.floor(((col + 1) * w) / cols) - x0);
                const ch = Math.max(1, Math.floor(((row + 1) * h) / rows) - y0);

                ctx.save();
                ctx.fillStyle = "rgba(255, 255, 255, 0.16)";
                ctx.fillRect(x0, y0, cw, ch);
                ctx.strokeStyle = "#E5A030";
                ctx.lineWidth = Math.max(1, Math.round(geo.dpr));
                ctx.strokeRect(x0 + 0.5, y0 + 0.5, Math.max(1, cw - 1), Math.max(1, ch - 1));
                ctx.restore();
            }
        }
    }

    function drawPixelLayer(ctx, cols, rows, w, h, colors) {
        if (!colors) return;
        let idx = 0;
        for (let r = 0; r < rows; r++) {
            const y0 = Math.floor((r * h) / rows);
            const y1 = Math.floor(((r + 1) * h) / rows);
            const ch = y1 - y0;
            for (let c = 0; c < cols; c++) {
                const hex = colors[idx++];
                if (hex) {
                    const x0 = Math.floor((c * w) / cols);
                    const x1 = Math.floor(((c + 1) * w) / cols);
                    ctx.fillStyle = hex;
                    ctx.fillRect(x0, y0, x1 - x0, ch);
                }
            }
        }
    }

    function renderAscii(inst, geo) {
        const { ctx, state } = inst;
        const { cols, rows, glyphs, colors, fontSizePx, editable } = state;
        const scale = geo.dpr * geo.zoom;

        ctx.setTransform(1, 0, 0, 1, 0, 0);
        ctx.fillStyle = state.lightBackground ? "#F5F2EB" : "#141414";
        ctx.fillRect(0, 0, geo.pixelWidth, geo.pixelHeight);

        ctx.setTransform(scale, 0, 0, scale, 0, 0);
        const fittedFontPx = Math.max(4, Math.min(geo.cellH * 0.88, geo.cellW * 1.75));
        ctx.font = `${fittedFontPx}px "JetBrains Mono", ui-monospace, SFMono-Regular, Menlo, Monaco, Consolas, monospace`;
        ctx.textAlign = "center";
        ctx.textBaseline = "middle";

        drawAsciiLayer(ctx, cols, rows, geo.cellW, geo.cellH, glyphs, colors);

        if (editable && inst.hoverCell) {
            const { row, col } = inst.hoverCell;
            if (row >= 0 && row < rows && col >= 0 && col < cols) {
                ctx.save();
                ctx.strokeStyle = "#E5A030";
                ctx.lineWidth = 1;
                ctx.strokeRect(
                    col * geo.cellW + 0.5,
                    row * geo.cellH + 0.5,
                    Math.max(1, geo.cellW - 1),
                    Math.max(1, geo.cellH - 1)
                );
                ctx.restore();
            }
        }
    }

    function drawAsciiLayer(ctx, cols, rows, cellW, cellH, glyphs, colors) {
        if (!glyphs || !colors) return;
        let idx = 0;
        let lastColor = null;
        for (let r = 0; r < rows; r++) {
            const cy = r * cellH + cellH * 0.5;
            for (let c = 0; c < cols; c++) {
                const ch = glyphs[idx];
                const hex = colors[idx] || "#EAE6DF";
                idx++;
                if (!ch || ch === " ") continue;

                if (hex !== lastColor) {
                    ctx.fillStyle = hex;
                    lastColor = hex;
                }
                ctx.fillText(ch, c * cellW + cellW * 0.5, cy);
            }
        }
    }

    function getCellFromPointer(inst, e) {
        const rect = inst.canvas.getBoundingClientRect();
        if (rect.width <= 0 || rect.height <= 0) return null;

        const { cols, rows } = inst.state;
        const relX = (e.clientX - rect.left) / rect.width;
        const relY = (e.clientY - rect.top) / rect.height;
        if (relX < 0 || relX >= 1 || relY < 0 || relY >= 1) {
            return null;
        }

        return {
            col: Math.min(cols - 1, Math.max(0, Math.floor(relX * cols))),
            row: Math.min(rows - 1, Math.max(0, Math.floor(relY * rows)))
        };
    }

    function applyCellPaint(state, row, col) {
        const idx = row * state.cols + col;
        if (state.mode === "ascii") {
            const nextGlyph = state.tool === "eraser" ? " " : state.activeGlyph;
            const defaultInk = state.lightBackground ? "#181818" : "#EAE6DF";
            const nextColor = state.tool === "eraser" ? defaultInk : state.primaryColor;
            if (state.glyphs[idx] === nextGlyph &&
                (state.colors[idx] || "").toUpperCase() === nextColor.toUpperCase()) {
                return false;
            }
            state.glyphs[idx] = nextGlyph;
            state.colors[idx] = nextColor;
            return true;
        }

        const nextHex = state.tool === "eraser" ? "" : state.primaryColor;
        if ((state.colors[idx] || "").toUpperCase() === nextHex.toUpperCase()) {
            return false;
        }
        state.colors[idx] = nextHex;
        return true;
    }

    function paintLine(state, r0, c0, r1, c1) {
        let changed = false;
        let dr = Math.abs(r1 - r0);
        let dc = Math.abs(c1 - c0);
        let sr = r0 < r1 ? 1 : -1;
        let sc = c0 < c1 ? 1 : -1;
        let err = dc - dr;

        let r = r0;
        let c = c0;
        while (true) {
            if (applyCellPaint(state, r, c)) {
                changed = true;
            }
            if (r === r1 && c === c1) break;
            const e2 = 2 * err;
            if (e2 > -dr) {
                err -= dr;
                c += sc;
            }
            if (e2 < dc) {
                err += dc;
                r += sr;
            }
        }
        return changed;
    }

    function floodFill(state, startRow, startCol) {
        const { rows, cols, mode } = state;
        const startIdx = startRow * cols + startCol;

        if (mode === "ascii") {
            const targetGlyph = state.glyphs[startIdx];
            const targetColor = (state.colors[startIdx] || "").toUpperCase();
            const newGlyph = state.activeGlyph;
            const newColor = state.primaryColor;
            if (targetGlyph === newGlyph && targetColor === newColor.toUpperCase()) {
                return false;
            }

            const visited = new Uint8Array(rows * cols);
            const queue = [startRow, startCol];
            visited[startIdx] = 1;
            let head = 0;

            while (head < queue.length) {
                const r = queue[head++];
                const c = queue[head++];
                const idx = r * cols + c;
                state.glyphs[idx] = newGlyph;
                state.colors[idx] = newColor;

                const neighbors = [
                    [r - 1, c],
                    [r + 1, c],
                    [r, c - 1],
                    [r, c + 1]
                ];
                for (const [nr, nc] of neighbors) {
                    if (nr < 0 || nr >= rows || nc < 0 || nc >= cols) continue;
                    const nIdx = nr * cols + nc;
                    if (visited[nIdx]) continue;
                    if (state.glyphs[nIdx] === targetGlyph &&
                        (state.colors[nIdx] || "").toUpperCase() === targetColor) {
                        visited[nIdx] = 1;
                        queue.push(nr, nc);
                    }
                }
            }
            return true;
        }

        const targetHex = (state.colors[startIdx] || "").toUpperCase();
        const newHex = state.primaryColor;
        if (targetHex === newHex.toUpperCase()) {
            return false;
        }

        const visited = new Uint8Array(rows * cols);
        const queue = [startRow, startCol];
        visited[startIdx] = 1;
        let head = 0;

        while (head < queue.length) {
            const r = queue[head++];
            const c = queue[head++];
            const idx = r * cols + c;
            state.colors[idx] = newHex;

            const neighbors = [
                [r - 1, c],
                [r + 1, c],
                [r, c - 1],
                [r, c + 1]
            ];
            for (const [nr, nc] of neighbors) {
                if (nr < 0 || nr >= rows || nc < 0 || nc >= cols) continue;
                const nIdx = nr * cols + nc;
                if (visited[nIdx]) continue;
                if ((state.colors[nIdx] || "").toUpperCase() === targetHex) {
                    visited[nIdx] = 1;
                    queue.push(nr, nc);
                }
            }
        }
        return true;
    }

    function commitToDotNet(inst) {
        const { state, dotNetRef } = inst;
        if (!dotNetRef) return;
        dotNetRef.invokeMethodAsync(
            "OnCanvasCommitted",
            state.mode,
            state.cols,
            state.rows,
            state.glyphs,
            state.colors
        );
    }

    function attachEvents(inst) {
        const { canvas } = inst;

        const onPointerDown = (e) => {
            if (!inst.state.editable || e.button !== 0) return;
            const cell = getCellFromPointer(inst, e);
            if (!cell) return;

            e.preventDefault();
            inst.hoverCell = cell;

            if (inst.state.tool === "eyedropper") {
                const idx = cell.row * inst.state.cols + cell.col;
                const glyph = inst.state.mode === "ascii"
                    ? (inst.state.glyphs[idx] || " ")
                    : "";
                const color = inst.state.colors[idx] || (inst.state.mode === "ascii" ? "#EAE6DF" : "");
                inst.dotNetRef?.invokeMethodAsync("OnEyedropperPicked", glyph, color);
                return;
            }

            if (inst.state.tool === "fill" || inst.state.tool === "fillbucket") {
                if (floodFill(inst.state, cell.row, cell.col)) {
                    render(inst);
                    commitToDotNet(inst);
                }
                return;
            }

            inst.isDrawing = true;
            inst.strokeChanged = applyCellPaint(inst.state, cell.row, cell.col);
            inst.lastCell = cell;
            try {
                canvas.setPointerCapture(e.pointerId);
            } catch {
                // Ignore if pointer capture is unavailable.
            }
            if (inst.strokeChanged) {
                render(inst);
            }
        };

        const onPointerMove = (e) => {
            if (!inst.state.editable) return;
            const cell = getCellFromPointer(inst, e);
            const hoverChanged =
                (cell?.row ?? -1) !== (inst.hoverCell?.row ?? -1) ||
                (cell?.col ?? -1) !== (inst.hoverCell?.col ?? -1);
            inst.hoverCell = cell;

            if (inst.isDrawing && cell) {
                const prev = inst.lastCell || cell;
                const painted = paintLine(inst.state, prev.row, prev.col, cell.row, cell.col);
                inst.lastCell = cell;
                if (painted) {
                    inst.strokeChanged = true;
                    render(inst);
                    return;
                }
            }

            if (hoverChanged) {
                render(inst);
            }
        };

        const finishStroke = (e) => {
            if (!inst.isDrawing) return;
            inst.isDrawing = false;
            inst.lastCell = null;
            try {
                if (canvas.hasPointerCapture(e.pointerId)) {
                    canvas.releasePointerCapture(e.pointerId);
                }
            } catch {
                // Ignore.
            }
            if (inst.strokeChanged) {
                inst.strokeChanged = false;
                commitToDotNet(inst);
            }
        };

        const onPointerLeave = () => {
            if (!inst.isDrawing && inst.hoverCell) {
                inst.hoverCell = null;
                render(inst);
            }
        };

        canvas.addEventListener("pointerdown", onPointerDown);
        canvas.addEventListener("pointermove", onPointerMove);
        canvas.addEventListener("pointerup", finishStroke);
        canvas.addEventListener("pointercancel", finishStroke);
        canvas.addEventListener("pointerleave", onPointerLeave);

        inst.cleanup = () => {
            canvas.removeEventListener("pointerdown", onPointerDown);
            canvas.removeEventListener("pointermove", onPointerMove);
            canvas.removeEventListener("pointerup", finishStroke);
            canvas.removeEventListener("pointercancel", finishStroke);
            canvas.removeEventListener("pointerleave", onPointerLeave);
        };
    }

    return {
        initOrUpdate: function (canvasEl, dotNetRef, state) {
            if (!canvasEl) return;

            let inst = instances.get(canvasEl);
            if (!inst) {
                const ctx = canvasEl.getContext("2d");
                if (!ctx) return;

                inst = {
                    canvas: canvasEl,
                    ctx,
                    dotNetRef,
                    state: createEmptyState(),
                    lastRevision: -1,
                    lastSyncVersion: -1,
                    isDrawing: false,
                    strokeChanged: false,
                    lastCell: null,
                    hoverCell: null,
                    geometry: null,
                    cleanup: null,
                    onWindowResize: null,
                    resizeObserver: null
                };
                instances.set(canvasEl, inst);
                inst.onWindowResize = () => render(inst);
                window.addEventListener("resize", inst.onWindowResize);
                const stageEl = canvasEl.closest(".pixcii-stage-viewport");
                if (stageEl && typeof ResizeObserver !== "undefined") {
                    inst.resizeObserver = new ResizeObserver(() => render(inst));
                    inst.resizeObserver.observe(stageEl);
                }
                attachEvents(inst);
            } else if (dotNetRef) {
                inst.dotNetRef = dotNetRef;
            }

            applyIncomingState(inst, state);
            render(inst);
        },

        dispose: function (canvasEl) {
            if (!canvasEl) return;
            const inst = instances.get(canvasEl);
            if (!inst) return;
            inst.cleanup?.();
            if (inst.onWindowResize) {
                window.removeEventListener("resize", inst.onWindowResize);
            }
            if (inst.resizeObserver) {
                inst.resizeObserver.disconnect();
            }
            instances.delete(canvasEl);
        },

        renderAsciiExportPreview: function (canvasEl, opts) {
            if (!canvasEl || !opts) return { width: 0, height: 0 };
            const ctx = canvasEl.getContext("2d");
            if (!ctx) return { width: 0, height: 0 };

            const cols = Math.max(1, opts.cols || 1);
            const rows = Math.max(1, opts.rows || 1);
            const fontSize = Math.max(8, Math.min(48, opts.fontSizePx || 16));
            const fontFamily = opts.fontFamily || "'JetBrains Mono', ui-monospace, monospace";
            const padding = Math.round(fontSize * 1.0);
            const fontSpec = `${fontSize}px ${fontFamily}`;

            ctx.font = fontSpec;
            const measured = ctx.measureText("M").width || fontSize * 0.6;
            const cellW = Math.max(4, Math.ceil(measured));
            const cellH = Math.max(6, Math.ceil(fontSize * 1.15));

            const width = cols * cellW + padding * 2;
            const height = rows * cellH + padding * 2;

            canvasEl.width = width;
            canvasEl.height = height;

            ctx.setTransform(1, 0, 0, 1, 0, 0);
            ctx.clearRect(0, 0, width, height);

            if (opts.backgroundHex) {
                ctx.fillStyle = opts.backgroundHex;
                ctx.fillRect(0, 0, width, height);
            }

            ctx.font = fontSpec;
            ctx.textAlign = "center";
            ctx.textBaseline = "middle";

            const glyphs = opts.glyphs || [];
            const colors = opts.colors || [];
            let idx = 0;
            let lastColor = null;

            for (let r = 0; r < rows; r++) {
                const cy = padding + r * cellH + cellH * 0.5;
                for (let c = 0; c < cols; c++) {
                    const ch = glyphs[idx];
                    const hex = colors[idx] || "#EAE6DF";
                    idx++;
                    if (!ch || ch === " ") continue;

                    if (hex !== lastColor) {
                        ctx.fillStyle = hex;
                        lastColor = hex;
                    }
                    ctx.fillText(ch, padding + c * cellW + cellW * 0.5, cy);
                }
            }

            return { width, height };
        },

        exportAsciiPng: function (canvasEl, fileName) {
            if (!canvasEl) return Promise.resolve(false);
            return new Promise((resolve) => {
                canvasEl.toBlob((blob) => {
                    if (!blob) {
                        resolve(false);
                        return;
                    }
                    const url = URL.createObjectURL(blob);
                    const anchor = document.createElement("a");
                    anchor.href = url;
                    anchor.download = fileName || "pixcii-ascii.png";
                    document.body.appendChild(anchor);
                    anchor.click();
                    document.body.removeChild(anchor);
                    setTimeout(() => URL.revokeObjectURL(url), 1000);
                    resolve(true);
                }, "image/png");
            });
        },

        exportAsciiImage: function (canvasEl, fileName, mimeType, quality) {
            if (!canvasEl) return Promise.resolve(false);
            return new Promise((resolve) => {
                canvasEl.toBlob((blob) => {
                    if (!blob) {
                        resolve(false);
                        return;
                    }
                    const url = URL.createObjectURL(blob);
                    const anchor = document.createElement("a");
                    anchor.href = url;
                    anchor.download = fileName || "pixcii-art.png";
                    document.body.appendChild(anchor);
                    anchor.click();
                    document.body.removeChild(anchor);
                    setTimeout(() => URL.revokeObjectURL(url), 1000);
                    resolve(true);
                }, mimeType || "image/png", quality);
            });
        },

        exportAsciiPngDirect: function (opts, fileName) {
            const tempCanvas = document.createElement("canvas");
            this.renderAsciiExportPreview(tempCanvas, opts);
            return this.exportAsciiPng(tempCanvas, fileName);
        }
    };
})();

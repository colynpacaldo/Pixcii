window.pixciiDownload = {
    saveBytes: function (fileName, mimeType, bytes) {
        const blob = new Blob([bytes], { type: mimeType || "application/octet-stream" });
        const url = URL.createObjectURL(blob);
        const anchor = document.createElement("a");
        anchor.href = url;
        anchor.download = fileName;
        document.body.appendChild(anchor);
        anchor.click();
        document.body.removeChild(anchor);
        setTimeout(() => URL.revokeObjectURL(url), 1000);
    },

    saveText: function (fileName, mimeType, text) {
        const blob = new Blob([text], { type: mimeType || "text/plain;charset=utf-8" });
        const url = URL.createObjectURL(blob);
        const anchor = document.createElement("a");
        anchor.href = url;
        anchor.download = fileName;
        document.body.appendChild(anchor);
        anchor.click();
        document.body.removeChild(anchor);
        setTimeout(() => URL.revokeObjectURL(url), 1000);
    },

    copyText: async function (text) {
        if (navigator.clipboard && window.isSecureContext) {
            await navigator.clipboard.writeText(text);
            return true;
        }

        const textarea = document.createElement("textarea");
        textarea.value = text;
        textarea.style.position = "fixed";
        textarea.style.left = "-9999px";
        document.body.appendChild(textarea);
        textarea.focus();
        textarea.select();

        let copied = false;
        try {
            copied = document.execCommand("copy");
        } finally {
            document.body.removeChild(textarea);
        }
        return copied;
    }
};

window.pixciiStorage = {
    getItem: function (key) {
        try {
            return window.localStorage.getItem(key);
        } catch {
            return null;
        }
    },

    setItem: function (key, value) {
        try {
            window.localStorage.setItem(key, value);
            return true;
        } catch {
            return false;
        }
    },

    removeItem: function (key) {
        try {
            window.localStorage.removeItem(key);
        } catch {
            // Ignore storage quota / privacy mode restrictions.
        }
    }
};

window.pixciiInput = (() => {
    const bindings = new WeakMap();
    const MAX_BYTES = 5 * 1024 * 1024;
    let pasteTargetRef = null;
    let globalPasteBound = false;

    async function sendFile(file, dotNetRef) {
        if (!file || !dotNetRef) return;
        if (file.type.toLowerCase() === "image/gif" || /\.gif$/i.test(file.name || "")) {
            await dotNetRef.invokeMethodAsync("OnExternalImageError", "GIFs aren't supported. Please use a PNG, JPG, or WebP image.");
            return;
        }
        const supportedTypes = ["image/png", "image/jpeg", "image/webp"];
        if (!supportedTypes.includes(file.type.toLowerCase()) && !/\.(png|jpe?g|webp)$/i.test(file.name || "")) {
            await dotNetRef.invokeMethodAsync("OnExternalImageError", "Please use a PNG, JPG, or WebP image.");
            return;
        }
        if (file.size > MAX_BYTES) {
            await dotNetRef.invokeMethodAsync("OnExternalImageError", "Image exceeds the 5 MB limit.");
            return;
        }
        try {
            const buffer = await file.arrayBuffer();
            const bytes = new Uint8Array(buffer);
            await dotNetRef.invokeMethodAsync("OnExternalImageBytes", bytes, file.name || "pasted-image.png");
        } catch {
            await dotNetRef.invokeMethodAsync("OnExternalImageError", "Failed to read dropped or pasted image.");
        }
    }

    function ensureGlobalPaste() {
        if (globalPasteBound) return;
        globalPasteBound = true;
        document.addEventListener("paste", (e) => {
            if (!pasteTargetRef) return;
            const items = e.clipboardData?.items;
            if (!items) return;

            for (const item of items) {
                if (item.kind === "file" && item.type.startsWith("image/")) {
                    const file = item.getAsFile();
                    if (file) {
                        e.preventDefault();
                        void sendFile(file, pasteTargetRef);
                        return;
                    }
                }
            }
        });
    }

    return {
        attach: function (dropZoneEl, dotNetRef, registerPaste = true) {
            if (!dropZoneEl || !dotNetRef) return;
            if (registerPaste) {
                ensureGlobalPaste();
                pasteTargetRef = dotNetRef;
            }
            if (bindings.has(dropZoneEl)) return;

            let dragDepth = 0;

            const onDragEnter = (e) => {
                if (!e.dataTransfer || !Array.from(e.dataTransfer.types || []).includes("Files")) return;
                e.preventDefault();
                dragDepth++;
                dropZoneEl.classList.add("pixcii-drop-active");
            };

            const onDragOver = (e) => {
                if (!e.dataTransfer || !Array.from(e.dataTransfer.types || []).includes("Files")) return;
                e.preventDefault();
                e.dataTransfer.dropEffect = "copy";
            };

            const onDragLeave = (e) => {
                if (dragDepth > 0) dragDepth--;
                if (dragDepth === 0) {
                    dropZoneEl.classList.remove("pixcii-drop-active");
                }
            };

            const onDrop = (e) => {
                e.preventDefault();
                dragDepth = 0;
                dropZoneEl.classList.remove("pixcii-drop-active");

                const files = e.dataTransfer?.files;
                if (!files || files.length === 0) return;

                const imageFile = Array.from(files).find((f) => f.type.startsWith("image/")) || files[0];
                if (imageFile.type.toLowerCase() === "image/gif" || /\.gif$/i.test(imageFile.name || "")) {
                    dotNetRef.invokeMethodAsync("OnExternalImageError", "GIFs aren't supported. Please use a PNG, JPG, or WebP image.");
                    return;
                }
                if (!["image/png", "image/jpeg", "image/webp"].includes(imageFile.type.toLowerCase()) &&
                    !/\.(png|jpe?g|webp)$/i.test(imageFile.name || "")) {
                    dotNetRef.invokeMethodAsync("OnExternalImageError", "Drop a PNG, JPG, or WebP image file.");
                    return;
                }
                void sendFile(imageFile, dotNetRef);
            };

            dropZoneEl.addEventListener("dragenter", onDragEnter);
            dropZoneEl.addEventListener("dragover", onDragOver);
            dropZoneEl.addEventListener("dragleave", onDragLeave);
            dropZoneEl.addEventListener("drop", onDrop);

            bindings.set(dropZoneEl, () => {
                dropZoneEl.removeEventListener("dragenter", onDragEnter);
                dropZoneEl.removeEventListener("dragover", onDragOver);
                dropZoneEl.removeEventListener("dragleave", onDragLeave);
                dropZoneEl.removeEventListener("drop", onDrop);
                if (pasteTargetRef === dotNetRef) {
                    pasteTargetRef = null;
                }
            });
        },

        dispose: function (dropZoneEl) {
            if (!dropZoneEl) return;
            const cleanup = bindings.get(dropZoneEl);
            if (cleanup) {
                cleanup();
                bindings.delete(dropZoneEl);
            }
        }
    };
})();

window.pixciiWorkspaceResize = (() => {
    let activeResize = null;

    function stopResize(commit) {
        if (!activeResize) return;

        const resize = activeResize;
        activeResize = null;
        window.removeEventListener("pointermove", resize.onMove);
        window.removeEventListener("pointerup", resize.onEnd);
        window.removeEventListener("pointercancel", resize.onEnd);
        document.body.classList.remove("pixcii-resizing");

        if (commit) {
            resize.dotNetRef.invokeMethodAsync("SetInspectorWidth", Math.round(resize.width))
                .catch((error) => console.error("Could not save inspector width.", error));
        }
    }

    return {
        start: function (handle, dotNetRef, pointerId, startX, minWidth, maxWidth) {
            stopResize(false);
            const root = handle?.parentElement;
            if (!root || !dotNetRef) return;

            const initialWidth = root.getBoundingClientRect().width;
            const availableMax = Math.max(minWidth, Math.min(maxWidth, window.innerWidth - 460));
            const resize = {
                dotNetRef,
                pointerId,
                startX,
                initialWidth,
                width: initialWidth,
                minWidth,
                maxWidth: availableMax,
                onMove: null,
                onEnd: null
            };

            resize.onMove = (event) => {
                if (event.pointerId !== resize.pointerId) return;
                resize.width = Math.max(
                    resize.minWidth,
                    Math.min(resize.maxWidth, resize.initialWidth + event.clientX - resize.startX)
                );
                root.style.setProperty("--px-inspector-width", `${resize.width}px`);
            };
            resize.onEnd = (event) => {
                if (event.pointerId !== resize.pointerId) return;
                stopResize(true);
            };

            activeResize = resize;
            document.body.classList.add("pixcii-resizing");
            window.addEventListener("pointermove", resize.onMove);
            window.addEventListener("pointerup", resize.onEnd);
            window.addEventListener("pointercancel", resize.onEnd);
        },

        cancel: function () {
            stopResize(false);
        }
    };
})();

window.pixciiAuth = {
    postJson: async function (url, payload) {
        try {
            const resp = await fetch(url, {
                method: "POST",
                credentials: "same-origin",
                headers: { "Content-Type": "application/json" },
                body: JSON.stringify(payload || {})
            });
            let data = null;
            try {
                data = await resp.json();
            } catch {
                // Empty response body (e.g. /auth/logout).
            }
            return {
                ok: resp.ok,
                status: resp.status,
                error: data && data.error ? data.error : null
            };
        } catch {
            return {
                ok: false,
                status: 0,
                error: "Network error while contacting the server."
            };
        }
    }
};

window.pixciiShortcuts = (() => {
    let activeRef = null;
    let boundHandler = null;

    function isEditableTarget(el) {
        if (!el) return false;
        if (el.isContentEditable) return true;
        const tag = el.tagName;
        if (tag === "TEXTAREA" || tag === "SELECT") return true;
        if (tag === "INPUT") {
            const type = (el.type || "text").toLowerCase();
            return type !== "range" && type !== "button" && type !== "checkbox" && type !== "color";
        }
        return false;
    }

    function hasOpenModal() {
        return Boolean(document.querySelector(".mud-dialog-container, [role='dialog']"));
    }

    return {
        attach: function (dotNetRef) {
            this.dispose();
            activeRef = dotNetRef;

            boundHandler = (e) => {
                if (!activeRef || hasOpenModal() || isEditableTarget(e.target)) {
                    return;
                }

                const key = (e.key || "").toLowerCase();
                if ((e.ctrlKey || e.metaKey) && !e.altKey) {
                    if (key === "z") {
                        e.preventDefault();
                        void activeRef.invokeMethodAsync("OnKeyboardShortcut", e.shiftKey ? "redo" : "undo");
                        return;
                    }
                    if (key === "y") {
                        e.preventDefault();
                        void activeRef.invokeMethodAsync("OnKeyboardShortcut", "redo");
                        return;
                    }
                    return;
                }

                if (e.ctrlKey || e.metaKey || e.altKey) {
                    return;
                }

                if (key === "b") {
                    e.preventDefault();
                    void activeRef.invokeMethodAsync("OnKeyboardShortcut", "tool:pencil");
                } else if (key === "e") {
                    e.preventDefault();
                    void activeRef.invokeMethodAsync("OnKeyboardShortcut", "tool:eraser");
                } else if (key === "g") {
                    e.preventDefault();
                    void activeRef.invokeMethodAsync("OnKeyboardShortcut", "tool:fill");
                } else if (key === "i") {
                    e.preventDefault();
                    void activeRef.invokeMethodAsync("OnKeyboardShortcut", "tool:eyedropper");
                }
            };

            document.addEventListener("keydown", boundHandler);
        },

        dispose: function () {
            if (boundHandler) {
                document.removeEventListener("keydown", boundHandler);
                boundHandler = null;
            }
            activeRef = null;
        }
    };
})();

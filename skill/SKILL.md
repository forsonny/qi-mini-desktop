---
name: qi-mini-desktop
description: Use Qi Mini Desktop to inspect or interact with native Windows applications, including a separate local Windows child desktop. Prefer background control for normal Windows UI. Use page automation for web content. Never use desktop automation to enter credentials or interact with Windows security prompts.
---

# Qi Mini Desktop

Use the qi-mini-desktop MCP tools qi_desktop and qi_batch. From the Qi Mini Desktop checkout, the local fallback is `node qi.mjs json` with a JSON object or array on standard input. Never send credentials or private keys.

1. Default to background. Call windows with a narrow find string and use the exact window token. For actions listed in preferChildFor, prefer a separately authorized child instance as in step 4. Obtain fresh window and control IDs there. If Qi reports sent=false, the action was withheld. Never replay a sent action in another session. For related low-risk actions default to one qi_batch of up to eight steps. Use qi_desktop for a single action.
2. Default to compound set and click. Use find for an exact unique accessible name or automation ID when known, otherwise inspect once and reuse the returned id in that window. Set checks the value. Give click an expect string when the resulting control name is known. An observedName alone does not prove success. Inspect unverified effects before dependent actions. Stop on warnings. Never repeat an action just because a response timed out.
3. Use inspect with changed for deltas across matching requests to the same MCP process. Truncated results may omit controls. Use capture only when needed. Use crop [x,y,width,height], annotate or ocr. Numbered boxes follow the order in tree.controls starting at 1. Convert image points by dividing by image.scale and adding the crop origin. Never infer success from a blank image.
4. For custom controls without a usable UI Automation action, capture the restored window first. In Qi 0.6.0 or later, use qi_desktop with mode virtual and move or single left click at [x,y], or drag with both at and to coordinates in one control. Verify each effect with a fresh capture before continuing. Queued messages can be ignored. Never switch modes to repeat an uncertain action.
5. For a supported app operation, use its dedicated API when pointer messages are unsuitable. In Photoshop use a standalone background photoshopSelect with the main window token, document set to the exact absolute path of the active saved file and rect [x,y,width,height] in document pixels. This replaces the selection. Check verified. Avoid virtual canvas drags in Photoshop.
6. If the operation needs real pointer input, use mode child if the user authorized a separate instance. Check child status first. If absent, open Qi via `node qi.mjs open` and leave Windows sign-in to the user. Reuse that viewer. Use launch with an absolute local exe in child only. Verify the new window is in that session. Never act on the host if launch redirected to a single-instance application.
7. Use window-relative at [x,y] for click, move or scroll, to [x,y] for drag destinations, key for shortcuts, and text for typing. Confirm focus before typing. Child and host share files. Save before signing out. The tray offers pause, resume, show, park and sign-out. Keep the viewer parked rather than minimized.
8. Physical mode can move the user's mouse and take focus. Obtain explicit permission for that target and action first. The user must accept the local confirmation. Do not automate consent. No physical batches. Never escalate automatically.

A batch stops on errors or warnings and does not roll back earlier steps. Coordinate one agent per input task. Preserve all host authorization and safety requirements.

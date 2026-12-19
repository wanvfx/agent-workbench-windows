import { useRef } from "react";
import { Dialog, DialogContent, DialogTitle } from "./ui/dialog";
import { Button } from "./ui/button";
import { useI18n } from "../i18n";

export function ManualCopyDialog({
  text,
  onClose,
  container,
}: {
  text: string | null;
  onClose: () => void;
  container?: Element | null;
}) {
  const { t } = useI18n();
  const field = useRef<HTMLTextAreaElement>(null);
  return (
    <Dialog open={text !== null} onOpenChange={(open) => !open && onClose()}>
      <DialogContent
        container={container}
        onOpenAutoFocus={(e) => {
          e.preventDefault();
          field.current?.focus();
          field.current?.select();
        }}
      >
        <DialogTitle>{t("copy.title")}</DialogTitle>
        <p>{t("copy.hint")}</p>
        <textarea
          ref={field}
          className="manual-copy-text"
          aria-label={t("copy.field")}
          readOnly
          value={text ?? ""}
          rows={8}
        />
        <Button type="button" onClick={onClose}>
          {t("common.close")}
        </Button>
      </DialogContent>
    </Dialog>
  );
}

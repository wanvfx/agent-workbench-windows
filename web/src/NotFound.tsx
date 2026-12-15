import { Button } from "./components/ui/button";
import { useI18n } from "./i18n";
import type { Route } from "./lib/route";

// An address whose session or assistant is not here (docs/architecture.md#http-api).
export function NotFound({
  route,
  reason,
  onHome,
}: {
  route: Route;
  reason?: string;
  onHome: () => void;
}) {
  const { t } = useI18n();
  const title =
    route.kind === "session"
      ? t("notFound.session")
      : route.kind === "assistant"
        ? t("notFound.assistant")
        : t("notFound.page");
  return (
    <div className="empty-conversation not-found" role="alert">
      <p className="not-found-code" aria-hidden>
        404
      </p>
      <h1>{title}</h1>
      <p>
        {reason ? reason + ". " : ""}
        {t("notFound.hint")}
      </p>
      <Button onClick={onHome}>{t("notFound.home")}</Button>
    </div>
  );
}

import { useContext, useEffect, useState } from "react";
import { Code2, Maximize2, Workflow } from "lucide-react";
import { CopyButton } from "./CopyButton";
import { useEnv } from "./media";
import { useI18n } from "../i18n";
import {
  DiagramCacheContext,
  drawMermaid,
  MERMAID_MAX,
  StreamingContext,
  svgImage,
  useThemeKey,
  type Drawn,
} from "./mermaid";

// A ```mermaid fence: the diagram once the reply is complete, its source
// until then, if it is too large, or if it does not parse.
export function MermaidBlock({ code }: { code: string }) {
  const { t: tr } = useI18n();
  const streaming = useContext(StreamingContext);
  const cache = useContext(DiagramCacheContext);
  const theme = useThemeKey();
  const env = useEnv();
  const wanted = !streaming && code.length <= MERMAID_MAX;
  const [drawn, setDrawn] = useState<Drawn | null>(() =>
    wanted ? (cache?.get(theme, code) ?? null) : null,
  );
  const [source, setSource] = useState(false);
  useEffect(() => {
    if (!wanted) return;
    const hit = cache?.get(theme, code);
    if (hit) {
      setDrawn(hit);
      return;
    }
    // Gone before its turn, or before it was drawn: nothing is kept for it.
    let gone = false;
    drawMermaid(code, theme, () => gone).then((d) => {
      if (!d || gone) return;
      // A library that did not load is not this diagram's fault: not kept.
      if (!("reload" in d && d.reload)) cache?.set(theme, code, d);
      setDrawn(d);
    });
    return () => {
      gone = true;
    };
  }, [wanted, code, theme, cache]);

  const svg = wanted && drawn && "svg" in drawn ? drawn : null;
  const failed = wanted && drawn && "error" in drawn ? drawn : null;
  const enlarge = () =>
    svg &&
    env.view(
      [
        {
          kind: "image",
          src: svgImage(svg.svg, svg.background),
          title: tr("transcript.diagram"),
        },
      ],
      0,
    );
  const showDiagram = svg && !source;
  return (
    <div className={"md-mermaid" + (showDiagram ? " drawn" : "")}>
      <div className="md-mermaid-tools">
        {svg && (
          <button
            type="button"
            className="copy-button"
            aria-label={
              source ? tr("transcript.showDiagram") : tr("transcript.showSource")
            }
            title={source ? tr("transcript.diagram") : tr("transcript.source")}
            onClick={() => setSource(!source)}
          >
            {source ? <Workflow size={12} /> : <Code2 size={12} />}
          </button>
        )}
        {showDiagram && (
          <button
            type="button"
            className="copy-button"
            aria-label={tr("transcript.enlargeDiagram")}
            title={tr("transcript.enlarge")}
            onClick={enlarge}
          >
            <Maximize2 size={12} />
          </button>
        )}
        <CopyButton text={code} label={tr("transcript.copyCode")} />
      </div>
      {showDiagram ? (
        <button
          type="button"
          className="md-mermaid-figure"
          aria-label={tr("transcript.diagramEnlarge")}
          onClick={enlarge}
          // Sanitized by Mermaid (strict security level).
          dangerouslySetInnerHTML={{ __html: svg.svg }}
        />
      ) : (
        <pre>
          <code className="language-mermaid">{code}</code>
        </pre>
      )}
      {failed && (
        <p className="md-mermaid-error">
          {tr("transcript.mermaid.failed", { error: failed.error })}
          {failed.reload && (
            <>
              {" "}
              <button
                type="button"
                className="md-mermaid-reload"
                onClick={() => location.reload()}
              >
                {tr("transcript.reload")}
              </button>
            </>
          )}
        </p>
      )}
    </div>
  );
}

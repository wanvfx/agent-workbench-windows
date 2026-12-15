import { CornerDownRight, Play, Send, X, Zap } from "lucide-react";
import { uploadUrl } from "./attachments";
import type { ViewItem } from "../transcript/media";
import { useI18n } from "../i18n";

// images: upload ids of the images added to it.
export type Queued = { id: string; text: string; images?: string[] };

// Messages waiting for the running turn to end, above the composer. Each can
// be steered into that turn now, or sent now once no turn runs.
export function QueueList({
  items,
  paused,
  running,
  note,
  onRemove,
  onResume,
  onSteer,
  onView,
}: {
  items: Queued[];
  paused: boolean;
  running: boolean;
  // Why a message was queued instead of steered.
  note?: string;
  onRemove: (id: string) => void;
  onResume: () => void;
  onSteer: (id: string) => void;
  onView?: (items: ViewItem[], index: number) => void;
}) {
  const { t: tr } = useI18n();
  if (!items.length) return null;
  const steer = running && !paused;
  return (
    <div className="queue" aria-label={tr("composer.queue.queuedAria")}>
      <div className="queue-head">
        <span>
          {paused
            ? tr("composer.queue.paused")
            : tr("composer.queue.queued")}
          {note && <span className="queue-note"> · {note}</span>}
        </span>
        {paused && (
          <button type="button" className="queue-resume" onClick={onResume}>
            <Play size={11} /> {tr("composer.queue.sendNext")}
          </button>
        )}
      </div>
      {items.map((q) => (
        <div key={q.id} className="queue-item">
          <CornerDownRight size={12} />
          {!!q.images?.length && (
            <span className="queue-images">
              {q.images.map((image, i, all) => (
                <button
                  key={image + i}
                  type="button"
                  className="queue-image"
                  aria-label={tr("composer.queue.viewImage")}
                  onClick={() =>
                    onView?.(
                      all.map((id) => ({
                        kind: "image",
                        src: uploadUrl(id),
                        title: tr("composer.queue.image"),
                      })),
                      i,
                    )
                  }
                >
                  <img src={uploadUrl(image)} alt="" />
                </button>
              ))}
            </span>
          )}
          <span className="queue-text">{q.text}</span>
          <button
            type="button"
            className="queue-steer"
            title={
              steer
                ? tr("composer.queue.steerTitle")
                : tr("composer.queue.sendNowTitle")
            }
            onClick={() => onSteer(q.id)}
          >
            {steer ? <Zap size={11} /> : <Send size={11} />}
            {steer ? tr("composer.queue.steer") : tr("composer.queue.sendNow")}
          </button>
          <button
            type="button"
            aria-label={tr("composer.queue.removeAria")}
            title={tr("composer.remove")}
            onClick={() => onRemove(q.id)}
          >
            <X size={12} />
          </button>
        </div>
      ))}
    </div>
  );
}

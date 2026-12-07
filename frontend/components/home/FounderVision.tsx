import Image from "next/image";
import { Quote } from "lucide-react";

import { Container } from "@/components/ui/container";
import { cn } from "@/lib/utils";

const FOUNDER = {
  name: "Mr. Shekappa",
  role: "Founder, Rashe Lifesciences Pvt Ltd",
  image: "/images/founder.webp",
  quote:
    "My vision is simple: no one, anywhere in the world, should go without a medicine because of what it costs.",
  note: "Exporting medicine means a buyer trusts us from thousands of miles away, and that trust is the foundation of our business.",
};

const HIGHLIGHTS = ["15 years of team experience", "ISO and WHO-GMP certified plants", "Worldwide supply"];

interface FounderVisionProps {
  /** "compact" for the home page, "full" adds highlights for the About page. */
  variant?: "compact" | "full";
  className?: string;
}

export function FounderVision({ variant = "compact", className }: FounderVisionProps) {
  const full = variant === "full";

  return (
    <section className={cn("bg-white py-12 sm:py-16", className)} aria-labelledby="founder-vision-heading">
      <Container>
        <div className="grid overflow-hidden rounded-3xl bg-brand-dark shadow-[0_24px_60px_rgba(7,63,50,0.22)] md:grid-cols-[minmax(0,5fr)_minmax(0,7fr)]">
          <div className="relative aspect-[4/5] w-full bg-slate-100 md:aspect-auto md:min-h-[460px]">
            <Image
              src={FOUNDER.image}
              alt={`${FOUNDER.name}, ${FOUNDER.role}`}
              fill
              sizes="(max-width: 768px) 100vw, 42vw"
              className="object-cover object-top"
            />
          </div>

          <div className="flex flex-col justify-center p-7 text-white sm:p-10 lg:p-14">
            <p className="inline-flex w-fit rounded-full bg-white px-4 py-2 text-xs font-bold uppercase tracking-[0.14em] text-brand-dark">
              Our founder&apos;s vision
            </p>
            <Quote aria-hidden="true" className="mt-6 size-9 fill-orange-400 text-orange-400" />
            <h2
              id="founder-vision-heading"
              className={cn(
                "mt-3 font-bold leading-tight tracking-[-0.02em]",
                full ? "text-2xl sm:text-3xl lg:text-4xl" : "text-2xl sm:text-3xl",
              )}
            >
              {FOUNDER.quote}
            </h2>
            <p className="mt-5 max-w-xl text-sm leading-6 text-emerald-50/85 sm:text-base sm:leading-7">{FOUNDER.note}</p>

            {full && (
              <ul className="mt-6 flex flex-wrap gap-2">
                {HIGHLIGHTS.map((item) => (
                  <li key={item} className="rounded-full border border-white/20 bg-white/10 px-3.5 py-1.5 text-xs font-medium text-emerald-50">
                    {item}
                  </li>
                ))}
              </ul>
            )}

            <div className="mt-8 border-t border-white/15 pt-5">
              <p className="font-bold">{FOUNDER.name}</p>
              <p className="mt-0.5 text-sm text-emerald-100/70">{FOUNDER.role}</p>
            </div>
          </div>
        </div>
      </Container>
    </section>
  );
}
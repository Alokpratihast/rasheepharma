
// import type { Metadata } from "next";

// import { AboutFAQ } from "@/components/about/AboutFAQ";
// import { AboutHero } from "@/components/about/AboutHero";
// import { AboutStory } from "@/components/about/AboutStory";
// import { Certifications } from "@/components/about/Certifications";
// import { CompanyFacts } from "@/components/about/CompanyFacts";
// import { Principles } from "@/components/about/Principles";
// import { ProductPortfolio } from "@/components/about/ProductPortfolio";
// import { WhatWeDo } from "@/components/about/WhatWeDo";
// import { WhoWeServe } from "@/components/about/WhoWeServe";

// export const metadata: Metadata = {
//   title: "About Us | Rashe Lifesciences",
//   description:
//     "Rashe Lifesciences is a Bangalore-based pharmaceutical company with 15 years of team experience, supplying quality medicines worldwide through ISO and WHO-GMP certified plants.",
// };

// export default function AboutPage() {
//   return (
//     <main className="bg-background">
//       <AboutHero />
//       <AboutStory />
//       <WhatWeDo />
//       <ProductPortfolio />
//       <WhoWeServe />
//       <Principles />
//       <Certifications />
//       <CompanyFacts />
//       <AboutFAQ />
//     </main>
//   );
// }


import type { Metadata } from "next";

import { AboutFAQ } from "@/components/about/AboutFAQ";
import { AboutHero } from "@/components/about/AboutHero";
import { AboutStory } from "@/components/about/AboutStory";
import { Certifications } from "@/components/about/Certifications";
import { CompanyFacts } from "@/components/about/CompanyFacts";
import { Principles } from "@/components/about/Principles";
import { ProductPortfolio } from "@/components/about/ProductPortfolio";
import { WhatWeDo } from "@/components/about/WhatWeDo";
import { WhoWeServe } from "@/components/about/WhoWeServe";
import { FounderVision } from "@/components/home/FounderVision";

export const metadata: Metadata = {
  title: "About Us | Rashe Lifesciences",
  description:
    "Rashe Lifesciences is a Bangalore-based pharmaceutical company with 15 years of team experience, supplying quality medicines worldwide through ISO and WHO-GMP certified plants.",
};

export default function AboutPage() {
  return (
    <main className="bg-background">
      <AboutHero />
      <FounderVision variant="full" />
      <AboutStory />
      <WhatWeDo />
      <ProductPortfolio />
      <WhoWeServe />
      <Principles />
      <Certifications />
      <CompanyFacts />
      <AboutFAQ />
    </main>
  );
}

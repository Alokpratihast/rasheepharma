"use client";
import Link from "next/link";
import {Pill,ArrowRight} from "lucide-react";
import {getApiAssetUrl} from "@/lib/api/client";
import {Container} from "@/components/ui/container";
import {HomeHeading} from "@/components/home/HomeHeading";
import type {Category} from "@/types/category";
import type {ProductList} from "@/types/product";
import {getCategoryHref} from "@/lib/category-url";
interface Props{categories:Category[];featuredProducts:ProductList[];}
export function CategoriesExplorer({categories}:Props){return <section className="bg-gradient-to-b from-[#f2faf7] via-white to-white py-16 sm:py-24"><Container>
<div className="flex flex-wrap items-end justify-between gap-5"><HomeHeading eyebrow="Browse by category" title="Explore our product range" description="Explore our pharmaceutical product categories."/><Link href="/categories" className="inline-flex items-center gap-2 rounded-full bg-brand-dark px-5 py-3 text-sm font-semibold text-white">View all categories <ArrowRight className="size-4"/></Link></div>
<div className="mt-9 grid grid-cols-2 gap-4 sm:grid-cols-3 lg:grid-cols-4">{categories.slice(0,8).map(c=><Link key={c.id} href={getCategoryHref(c)} className="group overflow-hidden rounded-2xl border bg-white shadow-sm transition hover:-translate-y-1 hover:shadow-lg"><div className="flex aspect-[4/3] items-center justify-center overflow-hidden bg-gradient-to-br from-emerald-50 to-slate-100">{c.imageUrl?<img src={getApiAssetUrl(c.imageUrl)??""} alt={c.name} className="h-full w-full object-cover transition group-hover:scale-105"/>:<Pill className="size-12 text-emerald-700"/>}</div><div className="p-4"><h3 className="line-clamp-2 font-semibold text-brand-dark">{c.name}</h3><p className="mt-1 line-clamp-2 text-xs text-muted-foreground">{c.description||"Explore products available in this category."}</p></div></Link>)}</div></Container></section>;}

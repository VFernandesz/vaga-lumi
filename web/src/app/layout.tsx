import type { Metadata } from "next";
import "./globals.css";

export const metadata: Metadata = {
  title: "Vaga.Lumi",
  description: "Copiloto auto-hospedado para a busca de emprego de quem programa.",
};

export default function RootLayout({ children }: LayoutProps<"/">) {
  return (
    <html lang="pt-BR">
      <body className="bg-slate-50 text-slate-900 antialiased">{children}</body>
    </html>
  );
}

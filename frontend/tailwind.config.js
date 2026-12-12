/** @type {import('tailwindcss').Config} */
export default {
  darkMode: ["class"],
  content: ["./index.html", "./src/**/*.{ts,tsx}"],
  theme: {
    extend: {
      colors: {
        background: "#090d16",
        surface: "#0f1624",
        panel: "#141d2f",
        border: "#1e293b",
        accent: "#38bdf8",
        bull: "#10b981",
        bear: "#ef4444",
        warn: "#f59e0b"
      }
    }
  },
  plugins: [],
};

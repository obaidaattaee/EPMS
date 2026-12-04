// Tailwind Play CDN configuration + early preference application (avoids theme/dir flash)
tailwind.config = {
  darkMode: 'class',
  theme: {
    extend: {
      colors: {
        // Adapted from the MongoDB DESIGN.md — see docs/DESIGN.md
        brand: {
          50: '#E3FCEF', 100: '#C3F0D2', 200: '#71F6BA', 300: '#00ED64', 400: '#00A35C',
          500: '#00684A', 600: '#00593F', 700: '#003D4F', 800: '#023430', 900: '#001E2B', 950: '#00141D'
        },
        ink: { DEFAULT: '#001E2B', 2: '#1C2D38', 3: '#3D4F5B', 4: '#5C6C7A', 5: '#7C8C9A', 6: '#A8B3BC' },
        gold: { 300: '#71F6BA', 400: '#00ED64', 500: '#00A35C', 600: '#00684A' }
      },
      fontFamily: {
        sans: ['Figtree', 'Almarai', '-apple-system', 'Segoe UI', 'Roboto', 'sans-serif'],
        mono: ['Source Code Pro', 'SF Mono', 'Menlo', 'Consolas', 'monospace']
      },
      borderRadius: { xs: '4px', sm: '6px', md: '8px', lg: '8px', xl: '12px', '2xl': '12px', '3xl': '16px' } // DESIGN.md: cards 12, modals 16
    }
  }
};

(function () {
  var lang = 'en', theme = 'light';
  try {
    lang = localStorage.getItem('epms.lang') || 'en';
    theme = localStorage.getItem('epms.theme') || 'light';
  } catch (e) { /* storage blocked: use defaults */ }
  var root = document.documentElement;
  root.lang = lang;
  root.dir = lang === 'ar' ? 'rtl' : 'ltr';
  if (theme === 'dark') root.classList.add('dark');
  var fav = document.createElement('link');
  fav.rel = 'icon';
  fav.href = "data:image/svg+xml,%3Csvg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 32 32'%3E%3Crect width='32' height='32' rx='8' fill='%2300ED64'/%3E%3Cpath d='M16 6l8 3v6c0 5-3.4 9-8 11-4.6-2-8-6-8-11V9z' fill='%23001E2B'/%3E%3C/svg%3E";
  document.head.appendChild(fav);
})();

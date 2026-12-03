// Tailwind Play CDN configuration + early preference application (avoids theme/dir flash)
tailwind.config = {
  darkMode: 'class',
  theme: {
    extend: {
      colors: {
        brand: {
          50: '#EEF2FA', 100: '#DCE4F4', 200: '#B9C8E8', 300: '#8EA5D6', 400: '#5F7DBF',
          500: '#3D5CA8', 600: '#1E3A8A', 700: '#172F6E', 800: '#122656', 900: '#0B1B3F', 950: '#07112A'
        },
        gold: { 300: '#E7CF7A', 400: '#D9B84A', 500: '#C9A227', 600: '#A8861C' }
      },
      fontFamily: {
        sans: ['Inter', 'IBM Plex Sans Arabic', 'system-ui', 'Segoe UI', 'sans-serif']
      }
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
  fav.href = "data:image/svg+xml,%3Csvg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 32 32'%3E%3Crect width='32' height='32' rx='8' fill='%23C9A227'/%3E%3Cpath d='M16 6l8 3v6c0 5-3.4 9-8 11-4.6-2-8-6-8-11V9z' fill='%230B1B3F'/%3E%3C/svg%3E";
  document.head.appendChild(fav);
})();

import { StrictMode } from 'react';
import { createRoot } from 'react-dom/client';
import { initI18n } from '@epms/i18n';
import { App } from './App';
import './styles.css';

initI18n();
createRoot(document.getElementById('root')!).render(<StrictMode><App /></StrictMode>);

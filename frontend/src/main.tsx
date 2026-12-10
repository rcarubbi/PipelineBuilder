import './plugins/register';
import { createRoot } from 'react-dom/client';
import { Router } from './Router';
import './styles.css';

createRoot(document.getElementById('root')!).render(<Router />);

import * as React from 'react';
import { createRoot } from 'react-dom/client';
import { Router } from './Router';
import './styles.css';

Object.assign(globalThis, { React });
createRoot(document.getElementById('root')!).render(<Router />);

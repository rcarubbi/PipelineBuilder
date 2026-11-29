import type { FormHTMLAttributes } from 'react';

export function FormCard({ className = '', ...props }: FormHTMLAttributes<HTMLFormElement>) {
  return <form {...props} noValidate className={`auth-card ${className}`.trim()} />;
}

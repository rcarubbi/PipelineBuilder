export function validateRequired(value: string, label: string): string | null {
  return value.trim() ? null : `${label} is required.`;
}

export function validateEmail(value: string): string | null {
  if (!value.trim()) return 'Email is required.';
  return /^[^\s@]+@[^\s@]+\.[^\s@]+$/.test(value.trim()) ? null : 'Enter a valid email address.';
}

export function validatePassword(value: string, label = 'Password'): string | null {
  if (!value) return `${label} is required.`;
  return value.length >= 12 ? null : `${label} must be at least 12 characters.`;
}

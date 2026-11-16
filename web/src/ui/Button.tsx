import type { ButtonHTMLAttributes } from 'react'

type Variant = 'primary' | 'secondary' | 'danger'

const styles: Record<Variant, string> = {
  primary: 'bg-accent text-white active:opacity-80',
  secondary: 'border border-accent text-accent active:bg-accent/10',
  danger: 'border border-danger text-danger active:bg-danger/10',
}

/** Thumb-sized (≥ 48 px) button. */
export function Button({ variant = 'primary', className = '', ...props }: ButtonHTMLAttributes<HTMLButtonElement> & { variant?: Variant }) {
  return (
    <button
      type="button"
      className={`block min-h-12 w-full rounded-xl px-4 text-[17px] font-semibold transition disabled:opacity-40 ${styles[variant]} ${className}`}
      {...props}
    />
  )
}

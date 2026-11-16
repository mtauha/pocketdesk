import type { ButtonHTMLAttributes } from 'react'

type Variant = 'primary' | 'secondary' | 'danger'

const styles: Record<Variant, string> = {
  primary: 'bg-accent text-white hover:brightness-110 active:opacity-80',
  secondary: 'border border-accent text-accent hover:bg-accent/10 active:bg-accent/15',
  danger: 'border border-danger text-danger hover:bg-danger/10 active:bg-danger/15',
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

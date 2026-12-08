import { File, type LucideProps } from "lucide-react";

export function CsvIcon(props: LucideProps) {
  return (
    <File strokeWidth={1.75} {...props}>
      <path d="M7.5 13.5h2.25m4.5 0h2.25M12.5 15.25c0 1-.35 1.55-1 2.25" />
    </File>
  );
}

import { CircleCheck, CircleX, Info, TriangleAlert } from "lucide-react";

export const feedbackIcons = {
  information: Info,
  success: CircleCheck,
  warning: TriangleAlert,
  error: CircleX,
};

export type FeedbackTone = keyof typeof feedbackIcons;

import { StrictMode } from 'react'
import { createRoot } from 'react-dom/client'
import './index.css'
import LapAnalysis from './LapAnalysis.jsx'

createRoot(document.getElementById('root')).render(
  <StrictMode>
    <LapAnalysis />
  </StrictMode>,
)
